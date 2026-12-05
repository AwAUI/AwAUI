import UIAbility from '@ohos.app.ability.UIAbility';
import AbilityConstant from '@ohos.app.ability.AbilityConstant';
import ConfigurationConstant from '@ohos.app.ability.ConfigurationConstant';
import { Configuration } from '@ohos.app.ability.Configuration';
import Want from '@ohos.app.ability.Want';
import window from '@ohos.window';
import display from '@ohos.display';
import deviceInfo from '@ohos.deviceInfo';
import inputMethod from '@ohos.inputMethod';
import pasteboard from '@ohos.pasteboard';
import vibrator from '@ohos.vibrator';
import pointer from '@ohos.multimodalInput.pointer';
import picker from '@ohos.file.picker';
import systemShare from '@hms.collaboration.systemShare';
import uniformTypeDescriptor from '@ohos.data.uniformTypeDescriptor';
import unifiedDataChannel from '@ohos.data.unifiedDataChannel';
import dragController from '@ohos.arkui.dragController';
import awaui from 'libawaui_ohos.so';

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
  private lastKeyboardHeightPx: number = 0;
  private lastTopPx: number = 0;
  private lastBottomPx: number = 0;
  private lastLeftPx: number = 0;
  private lastRightPx: number = 0;
  private nativeViewSlots: Map<string, NativeViewSlotState> = new Map();

  onCreate(want: Want, _launchParam: AbilityConstant.LaunchParam): void {
    this.syncDisplayMetrics();
    this.syncAllDisplays();
    try {
      display.on('add', () => this.syncAllDisplays());
      display.on('remove', () => this.syncAllDisplays());
      display.on('change', () => {
        this.syncDisplayMetrics();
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
  }

  onNewWant(want: Want, _launchParam: AbilityConstant.LaunchParam): void {
    if (want && want.uri) {
      awaui.notifyActivationUri(want.uri);
    }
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

  private registerHostCallbacks(): void {
    awaui.registerHostHandlers({
      showKeyboard: (keyboardType: number, enterKeyType: number, x: number, y: number, w: number, h: number) => {
        this.attachAndShowKeyboard(keyboardType, enterKeyType, x, y, w, h);
      },
      hideKeyboard: () => {
        this.detachKeyboard();
      },
      updateCursorRect: (x: number, y: number, w: number, h: number) => {
        if (!this.imeAttached) return;
        try {
          this.imeController.updateCursor({
            left: x * this.currentDensity,
            top: y * this.currentDensity,
            width: Math.max(1, w * this.currentDensity),
            height: Math.max(1, h * this.currentDensity)
          });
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
      setClipboard: (text: string) => {
        try {
          const data = pasteboard.createData(pasteboard.MIMETYPE_TEXT_PLAIN, text);
          pasteboard.getSystemPasteboard().setData(data);
        } catch {
        }
      },
      getClipboard: () => {
        try {
          pasteboard.getSystemPasteboard().getData().then((_data: pasteboard.PasteData) => {
            // 应用侧可按需通过自定义 NAPI 回调把 _data.getPrimaryText() 传回 OhosHostBridge
          }).catch(() => {
          });
        } catch {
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
        try {
          const documentPicker = new picker.DocumentViewPicker(this.context);
          const selectOptions = new picker.DocumentSelectOptions();
          selectOptions.maxSelectNumber = allowMultiple ? 100 : 1;
          if (filters && filters.length > 0) {
            selectOptions.fileSuffixFilters = filters.split(';').filter((item: string) => item.length > 0);
          }
          documentPicker.select(selectOptions).then((uris: Array<string>) => {
            AppStorage.setOrCreate('awaui_lastPickedFiles', uris);
          }).catch(() => {
          });
        } catch {
        }
      },
      saveFile: (_title: string, suggestedName: string, filters: string) => {
        try {
          const documentPicker = new picker.DocumentViewPicker(this.context);
          const saveOptions = new picker.DocumentSaveOptions();
          if (suggestedName && suggestedName.length > 0) {
            saveOptions.newFileNames = [suggestedName];
          }
          if (filters && filters.length > 0) {
            saveOptions.fileSuffixChoices = filters.split(';').filter((item: string) => item.length > 0);
          }
          documentPicker.save(saveOptions).then((uris: Array<string>) => {
            AppStorage.setOrCreate('awaui_lastSavedFiles', uris);
          }).catch(() => {
          });
        } catch {
        }
      },
      openFolder: (_title: string) => {
        try {
          const documentPicker = new picker.DocumentViewPicker(this.context);
          const selectOptions = new picker.DocumentSelectOptions();
          selectOptions.selectMode = picker.DocumentSelectMode.FOLDER;
          selectOptions.maxSelectNumber = 1;
          documentPicker.select(selectOptions).then((uris: Array<string>) => {
            AppStorage.setOrCreate('awaui_lastPickedFolder', uris.length > 0 ? uris[0] : '');
          }).catch(() => {
          });
        } catch {
        }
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
      }
    });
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
    const textConfig: inputMethod.TextConfig = {
      inputAttribute: {
        textInputType: keyboardType as inputMethod.TextInputType,
        enterKeyType: enterKeyType as inputMethod.EnterKeyType
      },
      cursorInfo: {
        left: cursorX * this.currentDensity,
        top: cursorY * this.currentDensity,
        width: Math.max(1, cursorW * this.currentDensity),
        height: Math.max(1, cursorH * this.currentDensity)
      }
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
        try {
          mainWin.on('avoidAreaChange', () => updateAvoidArea());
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

          // 窗口关闭拦截（API 15+ onWindowWillClose）
          mainWin.on('windowWillClose', () => {
            const cancelled: boolean = awaui.notifyCloseRequested();
            if (!cancelled) {
              this.context.terminateSelf();
            }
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
