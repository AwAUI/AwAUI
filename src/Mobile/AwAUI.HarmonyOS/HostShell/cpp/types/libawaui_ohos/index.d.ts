// libawaui_ohos.so（cpp/awaui_ohos_napi.cpp）向 ArkTS 导出的 NAPI 接口声明。
// 与 awaui_ohos_napi.cpp 的 napi_property_descriptor 列表、ets/EntryAbility.ets 的 registerHostHandlers 保持一致。

/** 多物理显示器描述（notifyDisplaysChanged 数组元素）。 */
export interface NativeDisplayInfo {
  displayId: number;
  isPrimary: boolean;
  pixelWidth: number;
  pixelHeight: number;
  density: number;
  refreshRate: number;
  workAreaX: number;
  workAreaY: number;
  workAreaWidth: number;
  workAreaHeight: number;
}

/** 单帧原生子视图槽位布局（commitNativeViewLayouts 数组元素）。 */
export interface NativeViewSlotLayout {
  handle: number;
  tag: string;
  x: number;
  y: number;
  width: number;
  height: number;
  clipX: number;
  clipY: number;
  clipWidth: number;
  clipHeight: number;
  radiusTopLeft: number;
  radiusTopRight: number;
  radiusBottomRight: number;
  radiusBottomLeft: number;
  zOrder: number;
  isVisible: boolean;
  renderScale: number;
}

/** C# OhosHostBridge 经 OhosHostCallbacks 函数指针调用的 ArkTS 处理器（registerHostHandlers 参数）。 */
export interface HostHandlers {
  showKeyboard: (keyboardType: number, enterKeyType: number, x: number, y: number, w: number, h: number) => void;
  hideKeyboard: () => void;
  updateCursorRect: (x: number, y: number, w: number, h: number) => void;
  showTextEditMenu: (x: number, y: number, w: number, h: number,
    canCut: boolean, canCopy: boolean, canPaste: boolean, canSelectAll: boolean) => void;
  hideTextEditMenu: () => void;
  setCursor: (shape: number) => void;
  setWindowTitle: (title: string) => void;
  setWindowDecorVisible: (visible: number) => void;
  setTransparentBackground: (transparent: number) => void;
  setWindowBackdrop: (backdrop: number) => void;
  beginWindowDragMove: () => void;
  minimizeWindow: () => void;
  maximizeWindow: () => void;
  recoverWindow: () => void;
  setFullScreen: (fullScreen: number) => void;
  setWindowSize: (widthDip: number, heightDip: number) => void;
  setWindowPosition: (xDip: number, yDip: number) => void;
  setWindowTopmost: (topmost: number) => void;
  activateWindow: () => void;
  applySystemBars: (statusStyle: number, navStyle: number, statusVisible: boolean, navVisible: boolean) => void;
  performHaptics: (kind: number) => void;
  /** 使用请求号匹配异步操作，结果经 onHostRequestResult 回传。 */
  hostRequest?: (requestId: number, operation: string, value: string) => void;
  setClipboard: (text: string) => void;
  /** 读取系统剪贴板后必须调用 onClipboardText 回传（读取失败或没有文本时传 null）。 */
  getClipboard: () => void;
  launchUri: (uri: string) => void;
  exitApplication: () => void;
  /** 三个选择器在返回前同步调用 beginFilePicker，完成时调用 onFilePickerResult。 */
  openFiles: (title: string, filters: string, allowMultiple: boolean) => void;
  saveFile: (title: string, suggestedName: string, filters: string) => void;
  openFolder: (title: string) => void;
  /** 可选：未提供时 NAPI 自动将 OhosHostCallbacks.Share 置空，C# IShareService.IsSupported 为 false（纯 OpenHarmony 宿主可移除 @hms.collaboration.systemShare）。 */
  share?: (title: string, text: string, uri: string, filePath: string) => void;
  startDragDrop: (text: string, html: string, filesNewline: string, allowedEffects: number) => boolean;
  attachNativeView: (handle: number, tag: string) => void;
  commitNativeViewLayouts: (batch: Array<NativeViewSlotLayout>) => void;
  focusNativeView: (handle: number, tag: string) => void;
  blurNativeView: (handle: number, tag: string) => void;
  detachNativeView: (handle: number, tag: string) => void;
  setWindowMenuBar: (windowId: number, menuJson: string) => void;
  showTrayIcon: (trayId: number, tooltip: string, menuJson: string) => void;
  updateTrayIcon: (trayId: number, tooltip: string, visible: boolean, menuJson: string) => void;
  hideTrayIcon: (trayId: number) => void;
  setTrayIconImage: (trayId: number, width: number, height: number, rgba: ArrayBuffer | undefined) => void;
  queryNotificationPermission: (requestId: number) => void;
  requestNotificationPermission: (requestId: number) => void;
  publishNotification: (json: string, iconWidth: number, iconHeight: number, iconRgba: ArrayBuffer | undefined) => void;
  cancelNotification: (nativeId: number) => void;
  cancelAllNotifications: () => void;
  showMessageBox: (json: string) => boolean;
  dismissMessageBox: (requestId: number) => void;
}

export const setDensity: (density: number) => void;
/** 设置渲染区（XComponent）左上角在物理屏幕中的绝对原点（px），用于 IME 光标与无障碍屏幕矩形换算。 */
export const setSurfaceScreenOrigin: (originXPx: number, originYPx: number) => void;
export const registerHostHandlers: (handlers: HostHandlers) => void;
export const notifySafeArea: (leftPx: number, topPx: number, rightPx: number, bottomPx: number, keyboardHeightPx: number) => void;
export const notifyLifecycle: (state: number) => void;
export const notifyMemoryLevel: (level: number) => void;
export const handleBackPress: () => boolean;
export const drainDispatcher: () => number;
export const notifyWheel: (x: number, y: number, deltaX: number, deltaY: number, precise?: boolean, phase?: number,
  momentumPhase?: number, pressedButtons?: number, modifiers?: number, timestampNs?: number) => void;
export const notifyMouseHover: (isHover: boolean, x?: number, y?: number, timestampNs?: number) => void;
export const notifyConfigChanged: (prefersDark: boolean, fontScale: number, prefersReducedMotion?: boolean, highContrast?: boolean) => void;
export const notifyDeviceType: (deviceType: number) => void;
export const notifyWindowState: (state: number) => void;
export const notifyWindowActivated: (activated: boolean) => void;
/** 通知渲染区（XComponent）获得或失去键盘焦点（同窗混合 ArkUI 控件时在 XComponent.onFocus / onBlur 调用以同步 IME 会话）。 */
export const notifyFocusChanged: (focused: boolean) => void;
export const notifyCloseRequested: () => boolean;
export const notifyActivationUri: (uri: string) => void;
export const notifyTitleButtonRect: (leftPx: number, topPx: number, widthPx: number, heightPx: number) => void;
export const imeCommit: (text: string, newCursorPosition?: number) => boolean;
export const imeComposing: (text: string, newCursorPosition?: number) => boolean;
export const imeFinishComposing: () => boolean;
export const imeDeleteBackward: () => boolean;
export const imeDeleteForward: () => boolean;
export const imeEditorAction: (action: number) => boolean;
export const imeTextMenuAction: (action: number) => boolean;
export const accessibilityHitTest: (physicalX: number, physicalY: number) => number;
export const accessibilityPerformAction: (nodeId: number, action: number) => boolean;
export const notifyDragEnter: (physicalX: number, physicalY: number, text: string, html: string, filesNewline: string,
  allowedEffects: number, modifiers: number) => number;
export const notifyDragOver: (physicalX: number, physicalY: number, allowedEffects: number, modifiers: number) => number;
export const notifyDragLeave: () => void;
export const notifyDragDrop: (physicalX: number, physicalY: number, text: string, html: string, filesNewline: string,
  allowedEffects: number, modifiers: number) => number;
export const notifyDragEnded: (accepted: boolean) => void;
export const notifyDisplaysChanged: (displays: Array<NativeDisplayInfo>) => void;
export const onMenuItemClicked: (windowId: number, itemId: number) => boolean;
export const onTrayClicked: (trayId: number) => boolean;
export const onTrayMenuItemClicked: (trayId: number, itemId: number) => boolean;
export const onNotificationPermissionResult: (requestId: number, status: number) => boolean;
export const onNotificationActivated: (nativeId: number, id: string, action: string, payload: string) => boolean;
export const onNotificationDismissed: (nativeId: number, reason: number) => boolean;
export const onMessageBoxResult: (requestId: number, buttonIndex: number) => boolean;
export const onHostRequestResult: (requestId: number, result: string | null) => boolean;
export const onClipboardText: (text: string | null) => boolean;

/** 同步领取当前选择请求的编号，无请求时为 0。 */
export const beginFilePicker: () => number;
/** 路径为 JSON 字符串数组，取消传空数组，失败传非零错误码。 */
export const onFilePickerResult: (requestId: number, pathsJson: string, errorCode: number) => boolean;
