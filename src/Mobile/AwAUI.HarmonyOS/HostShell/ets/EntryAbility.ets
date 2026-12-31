import UIAbility from '@ohos.app.ability.UIAbility';
import AbilityConstant from '@ohos.app.ability.AbilityConstant';
import ConfigurationConstant from '@ohos.app.ability.ConfigurationConstant';
import { Configuration } from '@ohos.app.ability.Configuration';
import Want from '@ohos.app.ability.Want';
import wantConstant from '@ohos.app.ability.wantConstant';
import window from '@ohos.window';
import display from '@ohos.display';
import deviceInfo from '@ohos.deviceInfo';
import inputMethod from '@ohos.inputMethod';
import pasteboard from '@ohos.pasteboard';
import vibrator from '@ohos.vibrator';
import pointer from '@ohos.multimodalInput.pointer';
import picker from '@ohos.file.picker';
import fileUri from '@ohos.file.fileuri';
import fileShare from '@ohos.fileshare';
import abilityAccessCtrl, { Permissions } from '@ohos.abilityAccessCtrl';
import type { BusinessError } from '@ohos.base';
import systemShare from '@hms.collaboration.systemShare';
import uniformTypeDescriptor from '@ohos.data.uniformTypeDescriptor';
import unifiedDataChannel from '@ohos.data.unifiedDataChannel';
import dragController from '@ohos.arkui.dragController';
import notificationManager from '@ohos.notificationManager';
import wantAgent from '@ohos.app.ability.wantAgent';
import commonEventManager from '@ohos.commonEventManager';
import image from '@ohos.multimedia.image';
import promptAction from '@ohos.promptAction';
import i18n from '@ohos.i18n';
import awaui from 'libawaui_ohos.so';

// ---- 通知 / 托盘桥接 ----
const NOTIFICATION_PARAM_NATIVE_ID = 'awaui.notification.nativeId';
const NOTIFICATION_PARAM_ID = 'awaui.notification.id';
const NOTIFICATION_PARAM_ACTION = 'awaui.notification.action';
const NOTIFICATION_PARAM_PAYLOAD = 'awaui.notification.payload';
const NOTIFICATION_DISMISS_EVENT = 'com.awaui.notification.DISMISS';
// 与 C# NotificationPermission 对齐：0 Unsupported / 1 NotDetermined / 2 Denied / 3 Granted
const PERMISSION_UNSUPPORTED = 0;
const PERMISSION_NOT_DETERMINED = 1;
const PERMISSION_DENIED = 2;
const PERMISSION_GRANTED = 3;
// 与 C# NotificationDismissReason 对齐：1 User
const DISMISS_REASON_USER = 1;

interface NotificationActionInput {
  id: string;
  title: string;
  destructive: boolean;
}

interface NotificationPayloadInput {
  nativeId: number;
  notificationId: string;
  title: string;
  subtitle?: string;
  body: string;
  urgency: number;
  silent: boolean;
  autoDeletedTime: number;
  payload?: string;
  actions: Array<NotificationActionInput>;
}

// ---- 原生消息框桥接（UIContext.getPromptAction().showDialog）----
// 与 C# OhosDialogService.DismissedIndex 对齐：返回手势 / 点遮罩 / 弹窗失败
const MESSAGE_BOX_DISMISSED = -1;

interface MessageBoxButtonInput {
  text: string;
  role: string;
  destructive: boolean;
  primary: boolean;
}

interface MessageBoxRequestInput {
  requestId: number;
  title: string;
  message?: string;
  kind: number;
  buttons: Array<MessageBoxButtonInput>;
}

interface MessageBoxLabels {
  ok: string;
  cancel: string;
  yes: string;
  no: string;
}

// showDialog 没有系统本地化的默认按钮文字（C# 只在应用自定义时传文字）：按系统语言取，应用可按需扩充
function defaultMessageBoxLabels(): MessageBoxLabels {
  let lang = '';
  try {
    lang = i18n.System.getSystemLanguage().toLowerCase();
  } catch {
  }
  if (lang.startsWith('zh')) {
    const traditional = lang.includes('hant') || lang.endsWith('-tw') || lang.endsWith('-hk') || lang.endsWith('-mo');
    return traditional
      ? { ok: '確定', cancel: '取消', yes: '是', no: '否' }
      : { ok: '确定', cancel: '取消', yes: '是', no: '否' };
  }
  return { ok: 'OK', cancel: 'Cancel', yes: 'Yes', no: 'No' };
}

function messageBoxButtonText(button: MessageBoxButtonInput, labels: MessageBoxLabels): string {
  if (button.text && button.text.length > 0) return button.text;
  switch (button.role) {
    case 'cancel':
      return labels.cancel;
    case 'yes':
      return labels.yes;
    case 'no':
      return labels.no;
    default:
      return labels.ok;
  }
}

/** 托盘状态快照：发布到 AppStorage('awaui_tray_icons')，由宿主 UI / 状态栏扩展渲染。 */
export interface TrayIconState {
  trayId: number;
  tooltip: string;
  visible: boolean;
  menuJson: string;
  icon?: image.PixelMap;
}

interface LocalCursorRect {
  x: number;
  y: number;
  w: number;
  h: number;
}

interface TextEditMenuState {
  visible: boolean;
  x: number;
  y: number;
  w: number;
  h: number;
  canCut: boolean;
  canCopy: boolean;
  canPaste: boolean;
  canSelectAll: boolean;
}

interface NativeDisplayPayload {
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

interface NativeViewSlotLayoutInput {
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

interface NativeViewSlotState extends NativeViewSlotLayoutInput {
  key: string;
  focused: boolean;
}

const EMPTY_TEXT_EDIT_MENU: TextEditMenuState = {
  visible: false,
  x: 0,
  y: 0,
  w: 0,
  h: 0,
  canCut: false,
  canCopy: false,
  canPaste: false,
  canSelectAll: false
};

// AppLifecycle 枚举值需与 AwAUI.Platform.AppLifecycle 保持一致
const LIFECYCLE_ACTIVE = 1;
const LIFECYCLE_INACTIVE = 2;
const LIFECYCLE_BACKGROUND = 3;
const LIFECYCLE_FOREGROUND = 4;

// WindowState 枚举值需与 AwAUI.Platform.WindowState 保持一致
const WINDOW_STATE_NORMAL = 0;
const WINDOW_STATE_MINIMIZED = 1;
const WINDOW_STATE_MAXIMIZED = 2;
const WINDOW_STATE_FULLSCREEN = 3;

// OhosDeviceType 枚举值需与 AwAUI.HarmonyOS.OhosDeviceType 保持一致
const DEVICE_PHONE = 0;
const DEVICE_TABLET = 1;
const DEVICE_TWO_IN_ONE = 2;
const DEVICE_WEARABLE = 3;
const DEVICE_TV = 4;

// AwAUI.Platform.CursorShape -> @ohos.multimodalInput.pointer.PointerStyle
function mapCursorShape(shape: number): pointer.PointerStyle {
  switch (shape) {
    case 1: // IBeam
      return pointer.PointerStyle.TEXT_CURSOR;
    case 2: // Hand
      return pointer.PointerStyle.HAND_POINTING;
    case 3: // Crosshair
      return pointer.PointerStyle.CROSS;
    case 4: // ResizeHorizontal
      return pointer.PointerStyle.WEST_EAST;
    case 5: // ResizeVertical
      return pointer.PointerStyle.NORTH_SOUTH;
    case 6: // Wait
      return pointer.PointerStyle.RUNNING;
    case 7: // NotAllowed
      return pointer.PointerStyle.CURSOR_FORBID;
    case 8: // None
      return pointer.PointerStyle.DEFAULT;
    case 11: // Move
      return pointer.PointerStyle.MOVE;
    default: // Arrow
      return pointer.PointerStyle.DEFAULT;
  }
}

function mapDeviceType(type: string): number {
  const lower = (type ?? '').toLowerCase();
  if (lower === '2in1' || lower === 'pc' || lower === 'desktop') return DEVICE_TWO_IN_ONE;
  if (lower === 'tablet') return DEVICE_TABLET;
  if (lower === 'wearable' || lower === 'litewearable') return DEVICE_WEARABLE;
  if (lower === 'tv') return DEVICE_TV;
  return DEVICE_PHONE;
}

export default class EntryAbility extends UIAbility {
  private mainWin: window.Window | null = null;
  private imeController: inputMethod.InputMethodController = inputMethod.getController();
  private imeAttached: boolean = false;
  private currentDensity: number = 3.0;
  private surfaceOriginXPx: number = 0;
  private surfaceOriginYPx: number = 0;
  private lastCursorRect: LocalCursorRect | null = null;
  private lastKeyboardHeightPx: number = 0;
  private lastTopPx: number = 0;
  private lastBottomPx: number = 0;
  private lastLeftPx: number = 0;
  private lastRightPx: number = 0;
  private nativeViewSlots: Map<string, NativeViewSlotState> = new Map();
  private trayIcons: Map<number, TrayIconState> = new Map();
  private dismissSubscriber: commonEventManager.CommonEventSubscriber | null = null;

  onCreate(want: Want, _launchParam: AbilityConstant.LaunchParam): void {
    this.syncDisplayMetrics();
    this.syncAllDisplays();
    try {
      display.on('add', () => this.syncAllDisplays());
      display.on('remove', () => this.syncAllDisplays());
      display.on('change', () => {
        this.syncDisplayMetrics();
        this.syncSurfaceScreenOrigin();
        this.syncAllDisplays();
      });
    } catch {
    }

    // 设备形态检测（Phone / Tablet / 2-in-1 / Wearable / TV）
    awaui.notifyDeviceType(mapDeviceType(deviceInfo.deviceType));

    // 初始系统配置（深色模式 / 字体缩放）
    this.syncConfiguration(this.context.config);

    // 转发启动 Deep Link / App Linking URI
    if (want && want.uri) {
      awaui.notifyActivationUri(want.uri);
    }

    this.registerHostCallbacks();
    this.subscribeNotificationDismiss();
    // 冷启动：由通知点击拉起时回传激活事件（C# 侧在 Activated 订阅后的下一帧派发）。
    this.forwardNotificationWant(want);
  }

  onNewWant(want: Want, _launchParam: AbilityConstant.LaunchParam): void {
    if (this.forwardNotificationWant(want)) {
      return;
    }
    if (want && want.uri) {
      awaui.notifyActivationUri(want.uri);
    }
  }

  onDestroy(): void {
    if (this.pickerRequest !== 0) {
      awaui.onFilePickerResult(this.pickerRequest, '[]', 0);
      this.pickerRequest = 0;
    }
    if (this.dismissSubscriber) {
      try {
        commonEventManager.unsubscribe(this.dismissSubscriber);
      } catch {
      }
      this.dismissSubscriber = null;
    }
  }

  /** 若 Want 来自 AwAUI 通知 WantAgent，转发给引擎并返回 true。 */
  private forwardNotificationWant(want: Want | undefined): boolean {
    const params = want?.parameters;
    if (!params) return false;
    const nativeId = params[NOTIFICATION_PARAM_NATIVE_ID];
    if (typeof nativeId !== 'number') return false;
    const id = params[NOTIFICATION_PARAM_ID];
    const action = params[NOTIFICATION_PARAM_ACTION];
    const payload = params[NOTIFICATION_PARAM_PAYLOAD];
    awaui.onNotificationActivated(
      nativeId,
      typeof id === 'string' ? id : '',
      typeof action === 'string' ? action : '',
      typeof payload === 'string' ? payload : ''
    );
    return true;
  }

  private subscribeNotificationDismiss(): void {
    try {
      commonEventManager.createSubscriber({ events: [NOTIFICATION_DISMISS_EVENT] })
        .then((subscriber) => {
          this.dismissSubscriber = subscriber;
          commonEventManager.subscribe(subscriber, (err, data) => {
            if (err) return;
            const params: Record<string, Object> | undefined = data.parameters;
            const nativeId: Object | undefined = params ? params[NOTIFICATION_PARAM_NATIVE_ID] : undefined;
            if (typeof nativeId === 'number') {
              awaui.onNotificationDismissed(nativeId, DISMISS_REASON_USER);
            }
          });
        })
        .catch(() => {
        });
    } catch {
    }
  }

  private async createNotificationWantAgent(
    nativeId: number,
    notificationId: string,
    actionId: string,
    payload: string,
    requestCode: number
  ): Promise<object> {
    return wantAgent.getWantAgent({
      wants: [{
        bundleName: this.context.abilityInfo.bundleName,
        abilityName: this.context.abilityInfo.name,
        parameters: {
          'awaui.notification.nativeId': nativeId,
          'awaui.notification.id': notificationId,
          'awaui.notification.action': actionId,
          'awaui.notification.payload': payload
        }
      }],
      actionType: wantAgent.OperationType.START_ABILITY,
      requestCode: requestCode,
      actionFlags: [wantAgent.WantAgentFlags.UPDATE_PRESENT_FLAG]
    });
  }

  private async createDismissWantAgent(nativeId: number): Promise<object> {
    return wantAgent.getWantAgent({
      wants: [{
        action: NOTIFICATION_DISMISS_EVENT,
        parameters: { 'awaui.notification.nativeId': nativeId }
      }],
      actionType: wantAgent.OperationType.SEND_COMMON_EVENT,
      requestCode: nativeId,
      actionFlags: [wantAgent.WantAgentFlags.UPDATE_PRESENT_FLAG]
    });
  }

  private async createRgbaPixelMap(width: number, height: number, rgba: ArrayBuffer | undefined): Promise<image.PixelMap | undefined> {
    if (!rgba || width <= 0 || height <= 0) return undefined;
    try {
      return await image.createPixelMap(rgba, {
        size: { width: width, height: height },
        srcPixelFormat: image.PixelMapFormat.RGBA_8888,
        pixelFormat: image.PixelMapFormat.RGBA_8888,
        editable: false
      });
    } catch {
      return undefined;
    }
  }

  private async publishNotification(json: string, iconWidth: number, iconHeight: number, iconRgba: ArrayBuffer | undefined): Promise<void> {
    let input: NotificationPayloadInput;
    try {
      input = JSON.parse(json) as NotificationPayloadInput;
    } catch {
      return;
    }
    try {
      // 每个通知占用一段 requestCode：主体 = nativeId * 4，按钮 = nativeId * 4 + 1..3
      const baseCode = (input.nativeId % 0x1FFFFFFF) * 4;
      const content = await this.createNotificationWantAgent(input.nativeId, input.notificationId, '', input.payload ?? '', baseCode);
      const removal = await this.createDismissWantAgent(input.nativeId);
      const buttons: Array<notificationManager.NotificationActionButton> = [];
      for (let i = 0; i < input.actions.length && i < 3; i++) {
        const action = input.actions[i];
        buttons.push({
          title: action.title,
          wantAgent: await this.createNotificationWantAgent(input.nativeId, input.notificationId, action.id, input.payload ?? '', baseCode + 1 + i)
        });
      }
      const largeIcon = await this.createRgbaPixelMap(iconWidth, iconHeight, iconRgba);
      const request: notificationManager.NotificationRequest = {
        id: input.nativeId,
        content: {
          notificationContentType: notificationManager.ContentType.NOTIFICATION_CONTENT_BASIC_TEXT,
          normal: {
            title: input.title,
            text: input.body,
            additionalText: input.subtitle ?? ''
          }
        },
        notificationSlotType: input.urgency === 2
          ? notificationManager.SlotType.SOCIAL_COMMUNICATION
          : (input.urgency === 0 || input.silent
            ? notificationManager.SlotType.CONTENT_INFORMATION
            : notificationManager.SlotType.SERVICE_INFORMATION),
        isAlertOnce: input.silent,
        wantAgent: content,
        removalWantAgent: removal,
        actionButtons: buttons,
        tapDismissed: true
      };
      if (largeIcon) {
        request.largeIcon = largeIcon;
      }
      if (input.autoDeletedTime > 0) {
        request.autoDeletedTime = Date.now() + input.autoDeletedTime;
      }
      await notificationManager.publish(request);
    } catch {
    }
  }

  private publishTrayIcons(): void {
    AppStorage.setOrCreate('awaui_tray_icons', Array.from(this.trayIcons.values()));
  }

  onConfigurationUpdate(newConfig: Configuration): void {
    this.syncConfiguration(newConfig);
  }

  private syncDisplayMetrics(): void {
    try {
      const defaultDisplay = display.getDefaultDisplaySync();
      this.currentDensity = defaultDisplay.densityPixels > 0 ? defaultDisplay.densityPixels : 3.0;
      AppStorage.setOrCreate('awaui_density', this.currentDensity);
      awaui.setDensity(this.currentDensity);
    } catch {
      AppStorage.setOrCreate('awaui_density', this.currentDensity);
      awaui.setDensity(this.currentDensity);
    }
  }

  private buildScreenCursorInfo(x: number, y: number, w: number, h: number): inputMethod.CursorInfo {
    const scale = this.currentDensity > 0 ? this.currentDensity : 3.0;
    return {
      left: Math.max(0, this.surfaceOriginXPx + x * scale),
      top: Math.max(0, this.surfaceOriginYPx + y * scale),
      width: Math.max(1, w * scale),
      height: Math.max(1, h * scale)
    };
  }

  private syncSurfaceScreenOrigin(): void {
    if (!this.mainWin) return;
    let originX = this.surfaceOriginXPx;
    let originY = this.surfaceOriginYPx;
    let resolved = false;
    try {
      const rect = this.mainWin.getUIContext().getComponentUtils().getRectangleById('awaui_surface');
      if (rect && rect.screenOffset && Number.isFinite(rect.screenOffset.x) && Number.isFinite(rect.screenOffset.y)) {
        originX = rect.screenOffset.x;
        originY = rect.screenOffset.y;
        resolved = true;
      } else if (rect && rect.windowOffset && Number.isFinite(rect.windowOffset.x) && Number.isFinite(rect.windowOffset.y)) {
        const winRect = this.mainWin.getWindowProperties().windowRect;
        originX = (winRect ? winRect.left : 0) + rect.windowOffset.x;
        originY = (winRect ? winRect.top : 0) + rect.windowOffset.y;
        resolved = true;
      }
    } catch {
    }
    if (!resolved) {
      try {
        const winRect = this.mainWin.getWindowProperties().windowRect;
        if (winRect && Number.isFinite(winRect.left) && Number.isFinite(winRect.top)) {
          originX = winRect.left;
          originY = winRect.top;
          resolved = true;
        }
      } catch {
      }
    }
    if (!resolved) return;

    const changed = originX !== this.surfaceOriginXPx || originY !== this.surfaceOriginYPx;
    this.surfaceOriginXPx = originX;
    this.surfaceOriginYPx = originY;
    awaui.setSurfaceScreenOrigin(originX, originY);
    if (changed && this.imeAttached && this.lastCursorRect) {
      try {
        const r = this.lastCursorRect;
        this.imeController.updateCursor(this.buildScreenCursorInfo(r.x, r.y, r.w, r.h));
      } catch {
      }
    }
  }

  private syncAllDisplays(): void {
    let defaultId = 0;
    try {
      defaultId = display.getDefaultDisplaySync().id;
    } catch {
    }

    const toPayload = (d: display.Display, isPrimary: boolean): NativeDisplayPayload => {
      const density = d.densityPixels > 0 ? d.densityPixels : this.currentDensity;
      const refreshRate = typeof d.refreshRate === 'number' && d.refreshRate > 0 ? d.refreshRate : 60.0;
      return {
        displayId: d.id,
        isPrimary: isPrimary,
        pixelWidth: d.width,
        pixelHeight: d.height,
        density: density,
        refreshRate: refreshRate,
        workAreaX: 0,
        workAreaY: 0,
        workAreaWidth: 0,
        workAreaHeight: 0
      };
    };

    try {
      display.getAllDisplays().then((displays: Array<display.Display>) => {
        if (!displays || displays.length === 0) return;
        const payloads: Array<NativeDisplayPayload> = [];
        for (let i = 0; i < displays.length; i++) {
          const d = displays[i];
          payloads.push(toPayload(d, d.id === defaultId || (defaultId === 0 && i === 0)));
        }
        awaui.notifyDisplaysChanged(payloads);
      }).catch(() => {
        try {
          const fallback = display.getDefaultDisplaySync();
          awaui.notifyDisplaysChanged([toPayload(fallback, true)]);
        } catch {
        }
      });
    } catch {
      try {
        const fallback = display.getDefaultDisplaySync();
        awaui.notifyDisplaysChanged([toPayload(fallback, true)]);
      } catch {
      }
    }
  }

  private resolveNativeViewKey(handle: number, tag: string): string {
    return tag && tag.length > 0 ? tag : String(handle);
  }

  private publishNativeViewSlots(): void {
    const ordered: Array<NativeViewSlotState> = Array.from(this.nativeViewSlots.values());
    ordered.sort((a: NativeViewSlotState, b: NativeViewSlotState) => a.zOrder - b.zOrder);
    AppStorage.setOrCreate('nativeViewSlots', ordered);
  }

  private syncConfiguration(config: Configuration | undefined): void {
    if (!config) return;
    const prefersDark = config.colorMode === ConfigurationConstant.ColorMode.COLOR_MODE_DARK;
    const fontScale = typeof config.fontSizeScale === 'number' && config.fontSizeScale > 0
      ? config.fontSizeScale
      : 1.0;
    awaui.notifyConfigChanged(prefersDark, fontScale, false, false);
  }

  // 开鸿 PC 会从 Want 中移除无权转授的 URI，但 startAbility 仍会成功。
  // 仅检查已有权限，不能因打开文件而把选择器的临时授权变为持久授权。
  /** @throws { BusinessError } 权限检查失败时，由 hostRequest 的拒绝回调通知 C#。 */
  private async canForwardDocument(path: string, uri: string): Promise<boolean> {
    let permission: Permissions;
    if (path.startsWith('/storage/Users/currentUser/Download/')) {
      if (path.startsWith('/storage/Users/currentUser/Download/' + this.context.abilityInfo.bundleName + '/')) {
        return true;
      }
      permission = 'ohos.permission.READ_WRITE_DOWNLOAD_DIRECTORY';
    } else if (path.startsWith('/storage/Users/currentUser/Documents/')) {
      permission = 'ohos.permission.READ_WRITE_DOCUMENTS_DIRECTORY';
    } else if (path.startsWith('/storage/Users/currentUser/Desktop/')) {
      permission = 'ohos.permission.READ_WRITE_DESKTOP_DIRECTORY';
    } else {
      return true;
    }
    const manager = abilityAccessCtrl.createAtManager();
    const token = this.context.applicationInfo.accessTokenId;
    if (manager.checkAccessTokenSync(token, permission) === abilityAccessCtrl.GrantStatus.PERMISSION_GRANTED ||
        manager.checkAccessTokenSync(token, 'ohos.permission.FILE_ACCESS_MANAGER') === abilityAccessCtrl.GrantStatus.PERMISSION_GRANTED ||
        manager.checkAccessTokenSync(token, 'ohos.permission.PROXY_AUTHORIZATION_URI') === abilityAccessCtrl.GrantStatus.PERMISSION_GRANTED) {
      return true;
    }
    const allowed = await fileShare.checkPersistentPermission([{ uri, operationMode: fileShare.OperationMode.READ_MODE }]);
    return allowed[0] === true;
  }

  /** @throws { BusinessError } 无法解析路径或系统拒绝启动时，由 hostRequest 的拒绝回调通知 C#。 */
  private async launchPath(path: string, folder: boolean): Promise<string | null> {
    const kaihongPC = deviceInfo.deviceType === 'pc' && deviceInfo.displayVersion.startsWith('KaihongOS ');
    const uri = fileUri.getUriFromPath(path);
    const want: Want = {
      action: 'ohos.want.action.viewData',
      uri: uri
    };
    if (folder) {
      // 目录不附带读授权。开鸿 PC 的文件管理器接收目录 URI，但未注册目录类型的隐式 Want。
      want.type = 'inode/directory';
      if (kaihongPC) {
        want.bundleName = 'com.kaihong.filemanager';
        want.moduleName = 'entry';
        want.abilityName = 'EntryAbility';
      }
    } else {
      if (kaihongPC && deviceInfo.sdkApiVersion >= 17 && uri.startsWith('file://docs/') &&
          !(await this.canForwardDocument(path, uri))) {
        return null;
      }
      want.flags = wantConstant.Flags.FLAG_AUTH_READ_URI_PERMISSION;
      const dot = path.lastIndexOf('.');
      if (dot > path.lastIndexOf('/') + 1 && dot < path.length - 1) {
        const typeId = uniformTypeDescriptor.getUniformDataTypeByFilenameExtension(path.slice(dot).toLowerCase());
        const mimeTypes = uniformTypeDescriptor.getTypeDescriptor(typeId).mimeTypes;
        if (mimeTypes.length > 0) { want.type = mimeTypes[0]; }
      }
    }
    await this.context.startAbility(want);
    return '';
  }

  /** @throws { BusinessError } 系统拒绝访问或内容转换失败时，由 hostRequest 的拒绝回调通知 C#。 */
  private async clipboardRequest(operation: string, value: string): Promise<string | null> {
    const board = pasteboard.getSystemPasteboard();
    if (operation === 'readText' || operation === 'readHtml') {
      const data = await board.getData();
      const html = operation === 'readHtml';
      if (!data.hasType(html ? pasteboard.MIMETYPE_TEXT_HTML : pasteboard.MIMETYPE_TEXT_PLAIN)) {
        return null;
      }
      const text = html ? data.getPrimaryHtml() : data.getPrimaryText();
      // 截断时不能切开 UTF-16 代理对。
      const limit = 1 << 24;
      if (text.length <= limit) { return text; }
      const last = text.charCodeAt(limit - 1);
      return text.slice(0, last >= 0xd800 && last <= 0xdbff ? limit - 1 : limit);
    }
    if (operation === 'clear') {
      await board.clearData();
    } else if (operation === 'writeText') {
      await board.setData(pasteboard.createData(pasteboard.MIMETYPE_TEXT_PLAIN, value));
    } else if (operation === 'writeHtml') {
      const record = pasteboard.createRecord(pasteboard.MIMETYPE_TEXT_HTML, value);
      const plain = (await StyledString.fromHtml(value)).getString();
      const data = pasteboard.createData(pasteboard.MIMETYPE_TEXT_PLAIN, plain);
      data.addRecord(record);
      await board.setData(data);
    } else {
      return null;
    }
    return '';
  }

  private pickerRequest: number = 0;

  private async pickDocuments(kind: string, filters: string, multiple: boolean, suggestedName: string = ''): Promise<void> {
    const id = awaui.beginFilePicker();
    if (id === 0) { return; }
    this.pickerRequest = id;
    try {
      const dialog = new picker.DocumentViewPicker(this.context);
      let uris: string[];
      if (kind === 'save') {
        const options = new picker.DocumentSaveOptions();
        if (suggestedName) { options.newFileNames = [suggestedName]; }
        if (filters) { options.fileSuffixChoices = filters.split(';'); }
        uris = await dialog.save(options);
      } else {
        const options = new picker.DocumentSelectOptions();
        options.maxSelectNumber = multiple ? 100 : 1;
        if (kind === 'folder') { options.selectMode = picker.DocumentSelectMode.FOLDER; }
        if (filters) { options.fileSuffixFilters = filters.split(';'); }
        uris = await dialog.select(options);
      }
      // 系统返回文件 URI。托管文件流和目录枚举需要本次授权对应的本地路径。
      const paths = uris.map((uri: string) => new fileUri.FileUri(uri).path);
      awaui.onFilePickerResult(id, JSON.stringify(paths), 0);
    } catch (error) {
      const code = (error as BusinessError).code;
      awaui.onFilePickerResult(id, '[]', code || -1);
    } finally {
      if (this.pickerRequest === id) { this.pickerRequest = 0; }
    }
  }

  private registerHostCallbacks(): void {
    awaui.registerHostHandlers({
      showKeyboard: (keyboardType: number, enterKeyType: number, x: number, y: number, w: number, h: number) => {
        this.attachAndShowKeyboard(keyboardType, enterKeyType, x, y, w, h);
      },
      hideKeyboard: () => {
        this.detachKeyboard();
      },
      updateCursorRect: (x: number, y: number, w: number, h: number) => {
        this.lastCursorRect = { x: x, y: y, w: w, h: h };
        if (!this.imeAttached) return;
        this.syncSurfaceScreenOrigin();
        try {
          this.imeController.updateCursor(this.buildScreenCursorInfo(x, y, w, h));
        } catch {
        }
      },
      showTextEditMenu: (
        x: number,
        y: number,
        w: number,
        h: number,
        canCut: boolean,
        canCopy: boolean,
        canPaste: boolean,
        canSelectAll: boolean
      ) => {
        const state: TextEditMenuState = {
          visible: canCut || canCopy || canPaste || canSelectAll,
          x,
          y,
          w,
          h,
          canCut,
          canCopy,
          canPaste,
          canSelectAll
        };
        AppStorage.setOrCreate('textEditMenu', state);
      },
      hideTextEditMenu: () => {
        AppStorage.setOrCreate('textEditMenu', EMPTY_TEXT_EDIT_MENU);
      },
      setCursor: (shape: number) => {
        if (!this.mainWin) return;
        try {
          const props = this.mainWin.getWindowProperties();
          if (shape === 8) {
            pointer.setPointerVisible(false);
          } else {
            pointer.setPointerVisible(true);
            pointer.setPointerStyle(props.id, mapCursorShape(shape));
          }
        } catch {
        }
      },
      setWindowTitle: (_title: string) => {
        // 自由多窗标题同步（API 支持时可转发至窗口装饰）
      },
      setWindowDecorVisible: (visible: number) => {
        if (!this.mainWin) return;
        try {
          const show = visible !== 0;
          this.mainWin.setWindowDecorVisible(show);
          this.mainWin.setWindowTitleMoveEnabled(show);
        } catch {
        }
      },
      setTransparentBackground: (transparent: number) => {
        const isTransparent = transparent !== 0;
        AppStorage.setOrCreate('awaui_transparent', isTransparent);
        if (!this.mainWin) return;
        try {
          this.mainWin.setWindowBackgroundColor(isTransparent ? '#00000000' : '#FFFFFFFF');
        } catch {
        }
      },
      setWindowBackdrop: (backdrop: number) => {
        AppStorage.setOrCreate('awaui_backdrop', backdrop);
        if (backdrop > 0 && this.mainWin) {
          try {
            this.mainWin.setWindowBackgroundColor('#00000000');
          } catch {
          }
        }
      },
      beginWindowDragMove: () => {
        if (!this.mainWin) return;
        try {
          this.mainWin.startMoving();
        } catch {
        }
      },
      minimizeWindow: () => {
        if (!this.mainWin) return;
        try {
          this.mainWin.minimize();
        } catch {
        }
      },
      maximizeWindow: () => {
        if (!this.mainWin) return;
        try {
          this.mainWin.maximize(window.MaximizePresentation.FOLLOW_APP_IMMERSIVE_SETTING);
        } catch {
        }
      },
      recoverWindow: () => {
        if (!this.mainWin) return;
        try {
          this.mainWin.recover();
        } catch {
        }
      },
      setFullScreen: (fullScreen: number) => {
        if (!this.mainWin) return;
        const win = this.mainWin;
        if (fullScreen) {
          win.maximize(window.MaximizePresentation.ENTER_IMMERSIVE).catch(() => {
            try {
              win.setWindowSystemBarEnable([]);
            } catch {
            }
          });
        } else {
          win.recover().catch(() => {
            try {
              win.setWindowSystemBarEnable(['status', 'navigation']);
            } catch {
            }
          });
        }
      },
      setWindowSize: (widthDip: number, heightDip: number) => {
        if (!this.mainWin) return;
        try {
          this.mainWin.resize(
            Math.max(1, Math.round(widthDip * this.currentDensity)),
            Math.max(1, Math.round(heightDip * this.currentDensity))
          );
        } catch {
        }
      },
      setWindowPosition: (xDip: number, yDip: number) => {
        if (!this.mainWin) return;
        try {
          this.mainWin.moveWindowTo(
            Math.round(xDip * this.currentDensity),
            Math.round(yDip * this.currentDensity)
          );
        } catch {
        }
      },
      setWindowTopmost: (topmost: number) => {
        if (!this.mainWin) return;
        try {
          this.mainWin.setWindowTopmost(topmost !== 0);
        } catch {
        }
      },
      activateWindow: () => {
        if (!this.mainWin) return;
        try {
          this.mainWin.showWindow();
        } catch {
        }
      },
      applySystemBars: (statusStyle: number, navStyle: number, statusVisible: boolean, navVisible: boolean) => {
        if (!this.mainWin) return;
        try {
          this.mainWin.setWindowSystemBarProperties({
            statusBarContentColor: statusStyle === 1 ? '#FFFFFF' : '#0F172A',
            navigationBarContentColor: navStyle === 1 ? '#FFFFFF' : '#0F172A'
          });
          const bars: Array<'status' | 'navigation'> = [];
          if (statusVisible) bars.push('status');
          if (navVisible) bars.push('navigation');
          this.mainWin.setWindowSystemBarEnable(bars);
        } catch {
        }
      },
      performHaptics: (kind: number) => {
        try {
          const duration = kind === 2 ? 28 : kind === 1 ? 18 : 10;
          vibrator.startVibration(
            { type: 'time', duration: duration },
            { id: 0, usage: 'touch' }
          );
        } catch {
        }
      },
      hostRequest: (id: number, operation: string, value: string) => {
        const task: Promise<string | null> = operation === 'launchFile' || operation === 'launchFolder'
          ? this.launchPath(value, operation === 'launchFolder')
          : this.clipboardRequest(operation, value);
        task.then((result: string | null) => {
          awaui.onHostRequestResult(id, result);
        }, () => {
          awaui.onHostRequestResult(id, null);
        });
      },
      setClipboard: (text: string) => {
        try {
          const data = pasteboard.createData(pasteboard.MIMETYPE_TEXT_PLAIN, text);
          pasteboard.getSystemPasteboard().setData(data);
        } catch {
        }
      },
      getClipboard: () => {
        // 结果必须经 onClipboardText 回传（没有文本或读取失败时传 null），否则 C# 侧等待超时后按 null 处理
        try {
          pasteboard.getSystemPasteboard().getData().then((data: pasteboard.PasteData) => {
            const hasText = data.getRecordCount() > 0 && data.hasType(pasteboard.MIMETYPE_TEXT_PLAIN);
            awaui.onClipboardText(hasText ? data.getPrimaryText() : null);
          }).catch(() => {
            awaui.onClipboardText(null);
          });
        } catch {
          awaui.onClipboardText(null);
        }
      },
      launchUri: (uri: string) => {
        try {
          this.context.openLink(uri);
        } catch {
        }
      },
      exitApplication: () => {
        try {
          this.context.terminateSelf();
        } catch {
        }
      },
      openFiles: (_title: string, filters: string, allowMultiple: boolean) => {
        this.pickDocuments('open', filters, allowMultiple);
      },
      saveFile: (_title: string, suggestedName: string, filters: string) => {
        this.pickDocuments('save', filters, false, suggestedName);
      },
      openFolder: (_title: string) => {
        this.pickDocuments('folder', '', false);
      },
      share: (title: string, text: string, uri: string, filePath: string) => {
        try {
          const utd = filePath && filePath.length > 0
            ? uniformTypeDescriptor.UniformDataType.FILE
            : (uri && uri.length > 0
              ? uniformTypeDescriptor.UniformDataType.HYPERLINK
              : uniformTypeDescriptor.UniformDataType.PLAIN_TEXT);
          const sharedData = new systemShare.SharedData({
            utd: utd,
            title: title || undefined,
            content: text || uri || undefined,
            uri: filePath || uri || undefined
          });
          const controller = new systemShare.ShareController(sharedData);
          controller.show(this.context, {
            selectionMode: systemShare.SelectionMode.SINGLE,
            previewMode: systemShare.SharePreviewMode.DEFAULT
          }).catch(() => {
          });
        } catch {
        }
      },
      startDragDrop: (text: string, html: string, filesNewline: string, _allowedEffects: number): boolean => {
        return this.startSystemDrag(text, html, filesNewline);
      },
      attachNativeView: (handle: number, tag: string) => {
        const key = this.resolveNativeViewKey(handle, tag);
        if (!this.nativeViewSlots.has(key)) {
          this.nativeViewSlots.set(key, {
            key: key,
            handle: handle,
            tag: tag ?? '',
            x: 0,
            y: 0,
            width: 0,
            height: 0,
            clipX: 0,
            clipY: 0,
            clipWidth: 0,
            clipHeight: 0,
            radiusTopLeft: 0,
            radiusTopRight: 0,
            radiusBottomRight: 0,
            radiusBottomLeft: 0,
            zOrder: 0,
            isVisible: false,
            focused: false,
            renderScale: this.currentDensity
          });
          this.publishNativeViewSlots();
        }
      },
      commitNativeViewLayouts: (batch: Array<NativeViewSlotLayoutInput>) => {
        if (!batch || batch.length === 0) return;
        let updated = false;
        for (let i = 0; i < batch.length; i++) {
          const item = batch[i];
          const key = this.resolveNativeViewKey(item.handle, item.tag);
          const existing = this.nativeViewSlots.get(key);
          // 仅更新已挂接的槽位，忽略已摘除的过期批次项，避免复活僵尸节点
          if (!existing) continue;
          updated = true;
          this.nativeViewSlots.set(key, {
            key: key,
            handle: item.handle,
            tag: item.tag ?? '',
            x: item.x,
            y: item.y,
            width: item.width,
            height: item.height,
            clipX: item.clipX,
            clipY: item.clipY,
            clipWidth: item.clipWidth,
            clipHeight: item.clipHeight,
            radiusTopLeft: item.radiusTopLeft,
            radiusTopRight: item.radiusTopRight,
            radiusBottomRight: item.radiusBottomRight,
            radiusBottomLeft: item.radiusBottomLeft,
            zOrder: item.zOrder,
            isVisible: item.isVisible,
            focused: existing.focused,
            renderScale: item.renderScale > 0 ? item.renderScale : this.currentDensity
          });
        }
        if (updated) {
          this.publishNativeViewSlots();
        }
      },
      focusNativeView: (handle: number, tag: string) => {
        const key = this.resolveNativeViewKey(handle, tag);
        let changed = false;
        this.nativeViewSlots.forEach((slot: NativeViewSlotState, slotKey: string) => {
          const nextFocus = slotKey === key;
          if (slot.focused !== nextFocus) {
            slot.focused = nextFocus;
            changed = true;
          }
        });
        if (changed) {
          this.publishNativeViewSlots();
        }
        try {
          focusControl.requestFocus(`awaui_native_view_${key}`);
        } catch {
        }
      },
      blurNativeView: (handle: number, tag: string) => {
        const key = this.resolveNativeViewKey(handle, tag);
        const slot = this.nativeViewSlots.get(key);
        if (slot && slot.focused) {
          slot.focused = false;
          this.publishNativeViewSlots();
        }
        try {
          focusControl.requestFocus('awaui_surface');
        } catch {
        }
      },
      detachNativeView: (handle: number, tag: string) => {
        const key = this.resolveNativeViewKey(handle, tag);
        if (this.nativeViewSlots.delete(key)) {
          this.publishNativeViewSlots();
        }
      },
      // ---- 原生菜单栏 / 托盘：状态发布到 AppStorage，由宿主 UI（或 2-in-1 状态栏扩展）渲染，
      //      用户点击后调用 awaui.onMenuItemClicked / onTrayClicked / onTrayMenuItemClicked 回传 ----
      setWindowMenuBar: (windowId: number, menuJson: string) => {
        AppStorage.setOrCreate(`awaui_menu_bar_${windowId}`, menuJson ?? '');
      },
      showTrayIcon: (trayId: number, tooltip: string, menuJson: string) => {
        const prev = this.trayIcons.get(trayId);
        this.trayIcons.set(trayId, {
          trayId: trayId,
          tooltip: tooltip ?? '',
          visible: true,
          menuJson: menuJson ?? '',
          icon: prev?.icon
        });
        this.publishTrayIcons();
      },
      updateTrayIcon: (trayId: number, tooltip: string, visible: boolean, menuJson: string) => {
        const prev = this.trayIcons.get(trayId);
        this.trayIcons.set(trayId, {
          trayId: trayId,
          tooltip: tooltip ?? '',
          visible: visible,
          menuJson: menuJson ?? '',
          icon: prev?.icon
        });
        this.publishTrayIcons();
      },
      hideTrayIcon: (trayId: number) => {
        const prev = this.trayIcons.get(trayId);
        if (prev?.icon) {
          prev.icon.release();
        }
        if (this.trayIcons.delete(trayId)) {
          this.publishTrayIcons();
        }
      },
      setTrayIconImage: (trayId: number, width: number, height: number, rgba: ArrayBuffer | undefined) => {
        this.createRgbaPixelMap(width, height, rgba).then((pixelMap) => {
          const prev = this.trayIcons.get(trayId);
          if (!prev) {
            pixelMap?.release();
            return;
          }
          prev.icon?.release();
          prev.icon = pixelMap;
          this.publishTrayIcons();
        });
      },
      // ---- 系统通知（@ohos.notificationManager）----
      queryNotificationPermission: (requestId: number) => {
        notificationManager.isNotificationEnabled()
          .then((enabled: boolean) => {
            awaui.onNotificationPermissionResult(requestId, enabled ? PERMISSION_GRANTED : PERMISSION_NOT_DETERMINED);
          })
          .catch(() => {
            awaui.onNotificationPermissionResult(requestId, PERMISSION_UNSUPPORTED);
          });
      },
      requestNotificationPermission: (requestId: number) => {
        notificationManager.requestEnableNotification(this.context)
          .then(() => {
            awaui.onNotificationPermissionResult(requestId, PERMISSION_GRANTED);
          })
          .catch(() => {
            awaui.onNotificationPermissionResult(requestId, PERMISSION_DENIED);
          });
      },
      publishNotification: (json: string, iconWidth: number, iconHeight: number, iconRgba: ArrayBuffer | undefined) => {
        this.publishNotification(json, iconWidth, iconHeight, iconRgba);
      },
      cancelNotification: (nativeId: number) => {
        notificationManager.cancel(nativeId).catch(() => {
        });
      },
      cancelAllNotifications: () => {
        notificationManager.cancelAll().catch(() => {
        });
      },
      // ---- 原生消息框 ----
      showMessageBox: (json: string): boolean => {
        return this.showMessageBox(json);
      },
      dismissMessageBox: (_requestId: number) => {
        // showDialog 没有关闭接口：C# 侧已按取消结束等待，对话框留到用户关闭，之后回传的结果会被忽略
      }
    });
  }

  // 按钮从左到右即 C# 传入顺序（确认在最右）；回传的 index 是该数组下标
  private showMessageBox(json: string): boolean {
    if (!this.mainWin) return false;
    let request: MessageBoxRequestInput;
    try {
      request = JSON.parse(json) as MessageBoxRequestInput;
    } catch {
      return false;
    }
    const requestId = request.requestId;
    const labels = defaultMessageBoxLabels();
    const buttons: Array<promptAction.Button> = [];
    const inputs: Array<MessageBoxButtonInput> = request.buttons ?? [];
    for (let i = 0; i < inputs.length; i++) {
      const input = inputs[i];
      buttons.push({
        text: messageBoxButtonText(input, labels),
        color: input.destructive
          ? $r('sys.color.ohos_id_color_warning')
          : $r('sys.color.ohos_id_color_text_primary_activated'),
        primary: input.primary
      });
    }
    if (buttons.length === 0) return false;
    try {
      this.mainWin.getUIContext().getPromptAction().showDialog({
        title: request.title && request.title.length > 0 ? request.title : undefined,
        message: request.message && request.message.length > 0 ? request.message : undefined,
        buttons: buttons
      }).then((response: promptAction.ShowDialogSuccessResponse) => {
        awaui.onMessageBoxResult(requestId, response.index);
      }).catch(() => {
        // 返回手势 / 点遮罩关闭时 Promise 被拒绝
        awaui.onMessageBoxResult(requestId, MESSAGE_BOX_DISMISSED);
      });
      return true;
    } catch {
      return false;
    }
  }

  private startSystemDrag(text: string, html: string, filesNewline: string): boolean {
    if (!this.mainWin) return false;
    try {
      const data = new unifiedDataChannel.UnifiedData();
      let hasRecord = false;

      if (text && text.length > 0) {
        const plain = new unifiedDataChannel.PlainText();
        plain.textContent = text;
        data.addRecord(plain);
        hasRecord = true;
      }
      if (html && html.length > 0) {
        const htmlRec = new unifiedDataChannel.HTML();
        htmlRec.htmlContent = html;
        if (text && text.length > 0) {
          htmlRec.plainContent = text;
        }
        data.addRecord(htmlRec);
        hasRecord = true;
      }
      if (filesNewline && filesNewline.length > 0) {
        const paths = filesNewline.split('\n').filter((p: string) => p.trim().length > 0);
        for (let i = 0; i < paths.length; i++) {
          const fileRec = new unifiedDataChannel.File();
          fileRec.uri = paths[i].trim();
          data.addRecord(fileRec);
          hasRecord = true;
        }
      }

      if (!hasRecord) return false;

      const dragInfo: dragController.DragInfo = {
        pointerId: 0,
        data: data,
        extraParams: ''
      };
      const uiContext = this.mainWin.getUIContext();
      uiContext.getDragController().executeDrag(undefined, dragInfo).then((event: dragController.DragEventParam) => {
        const accepted = event.event.getResult() === DragResult.DRAG_SUCCESSFUL;
        awaui.notifyDragEnded(accepted);
      }).catch(() => {
        awaui.notifyDragEnded(false);
      });
      return true;
    } catch {
      return false;
    }
  }

  private attachAndShowKeyboard(
    keyboardType: number,
    enterKeyType: number,
    cursorX: number,
    cursorY: number,
    cursorW: number,
    cursorH: number
  ): void {
    this.lastCursorRect = { x: cursorX, y: cursorY, w: cursorW, h: cursorH };
    this.syncSurfaceScreenOrigin();
    const textConfig: inputMethod.TextConfig = {
      inputAttribute: {
        textInputType: keyboardType as inputMethod.TextInputType,
        enterKeyType: enterKeyType as inputMethod.EnterKeyType
      },
      cursorInfo: this.buildScreenCursorInfo(cursorX, cursorY, cursorW, cursorH)
    };

    this.imeController.attach(true, textConfig).then(() => {
      if (!this.imeAttached) {
        this.imeAttached = true;
        this.imeController.on('insertText', (text: string) => {
          awaui.imeCommit(text, 1);
        });
        this.imeController.on('deleteLeft', (length: number) => {
          for (let i = 0; i < Math.max(1, length); i++) {
            awaui.imeDeleteBackward();
          }
        });
        this.imeController.on('deleteRight', (length: number) => {
          for (let i = 0; i < Math.max(1, length); i++) {
            awaui.imeDeleteForward();
          }
        });
        this.imeController.on('sendFunctionKey', (fnKey: inputMethod.FunctionKey) => {
          awaui.imeEditorAction(fnKey.enterKeyType as number);
        });
        try {
          this.imeController.on('setPreviewText', (text: string) => {
            awaui.imeComposing(text, 1);
          });
          this.imeController.on('finishTextPreview', () => {
            awaui.imeFinishComposing();
          });
        } catch {
        }
      }
    }).catch(() => {
    });
  }

  private detachKeyboard(): void {
    this.lastCursorRect = null;
    if (!this.imeAttached) return;
    this.imeAttached = false;
    try {
      this.imeController.off('insertText');
      this.imeController.off('deleteLeft');
      this.imeController.off('deleteRight');
      this.imeController.off('sendFunctionKey');
      this.imeController.off('setPreviewText');
      this.imeController.off('finishTextPreview');
      this.imeController.detach();
    } catch {
    }
  }

  onWindowStageCreate(windowStage: window.WindowStage): void {
    windowStage.loadContent('pages/Index', () => {
      windowStage.getMainWindow().then((mainWin: window.Window) => {
        this.mainWin = mainWin;
        try {
          mainWin.setWindowLayoutFullScreen(true);
        } catch {
        }

        const updateAvoidArea = () => {
          try {
            const sys = mainWin.getWindowAvoidArea(window.AvoidAreaType.TYPE_SYSTEM);
            const nav = mainWin.getWindowAvoidArea(window.AvoidAreaType.TYPE_NAVIGATION_INDICATOR);
            this.lastLeftPx = Math.max(sys.leftRect.width, nav.leftRect.width);
            this.lastTopPx = Math.max(sys.topRect.height, nav.topRect.height);
            this.lastRightPx = Math.max(sys.rightRect.width, nav.rightRect.width);
            this.lastBottomPx = Math.max(sys.bottomRect.height, nav.bottomRect.height);
            awaui.notifySafeArea(
              this.lastLeftPx,
              this.lastTopPx,
              this.lastRightPx,
              this.lastBottomPx,
              this.lastKeyboardHeightPx
            );
          } catch {
          }
        };

        updateAvoidArea();
        this.syncSurfaceScreenOrigin();
        try {
          mainWin.on('windowRectChange', () => this.syncSurfaceScreenOrigin());
          mainWin.on('avoidAreaChange', () => {
            updateAvoidArea();
            this.syncSurfaceScreenOrigin();
          });
          mainWin.on('keyboardHeightChange', (heightPx: number) => {
            this.lastKeyboardHeightPx = heightPx;
            awaui.notifySafeArea(
              this.lastLeftPx,
              this.lastTopPx,
              this.lastRightPx,
              this.lastBottomPx,
              this.lastKeyboardHeightPx
            );
          });

          // 窗口激活 / 失活事件
          mainWin.on('windowEvent', (eventType: window.WindowEventType) => {
            if (eventType === window.WindowEventType.WINDOW_ACTIVE || eventType === window.WindowEventType.WINDOW_SHOWN) {
              awaui.notifyWindowActivated(true);
              awaui.notifyLifecycle(LIFECYCLE_ACTIVE);
            } else if (eventType === window.WindowEventType.WINDOW_INACTIVE || eventType === window.WindowEventType.WINDOW_HIDDEN) {
              awaui.notifyWindowActivated(false);
              awaui.notifyLifecycle(LIFECYCLE_INACTIVE);
            }
          });

          // 窗口状态同步（Normal / Minimized / Maximized / FullScreen）
          mainWin.on('windowStatusChange', (status: window.WindowStatusType) => {
            if (status === window.WindowStatusType.FULL_SCREEN) {
              awaui.notifyWindowState(WINDOW_STATE_FULLSCREEN);
            } else if (status === window.WindowStatusType.MAXIMIZE) {
              awaui.notifyWindowState(WINDOW_STATE_MAXIMIZED);
            } else if (status === window.WindowStatusType.MINIMIZE) {
              awaui.notifyWindowState(WINDOW_STATE_MINIMIZED);
            } else {
              awaui.notifyWindowState(WINDOW_STATE_NORMAL);
            }
          });

          // 窗口关闭拦截（API 15+ windowWillClose）：Promise 解析为 true 时阻止关闭，false 时由系统继续关闭窗口
          mainWin.on('windowWillClose', (): Promise<boolean> => {
            const cancelled: boolean = awaui.notifyCloseRequested();
            return Promise.resolve(cancelled);
          });

          // PC/2-in-1 自由窗口右上角三键避让矩形
          mainWin.on('windowTitleButtonRectChange', (rect: window.TitleButtonRect) => {
            awaui.notifyTitleButtonRect(rect.right, rect.top, rect.width, rect.height);
          });
        } catch {
        }
      });
    });
  }

  onForeground(): void {
    awaui.notifyLifecycle(LIFECYCLE_FOREGROUND);
    awaui.notifyLifecycle(LIFECYCLE_ACTIVE);
  }

  onBackground(): void {
    this.detachKeyboard();
    awaui.notifyLifecycle(LIFECYCLE_BACKGROUND);
  }

  onMemoryLevel(level: AbilityConstant.MemoryLevel): void {
    awaui.notifyMemoryLevel(level as number);
  }
}
