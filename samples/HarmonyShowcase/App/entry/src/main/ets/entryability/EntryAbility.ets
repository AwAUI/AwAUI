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
import { systemShare } from '@kit.ShareKit';
import { uniformTypeDescriptor as utd } from '@kit.ArkData';
import hilog from '@ohos.hilog';
import awaui from 'libawaui_ohos.so';

const LIFECYCLE_ACTIVE = 1;
const LIFECYCLE_BACKGROUND = 3;
const LIFECYCLE_FOREGROUND = 4;

export default class EntryAbility extends UIAbility {
  private windowStage: window.WindowStage | null = null;
  private mainWin: window.Window | null = null;
  private subWindows: Map<number, window.Window> = new Map<number, window.Window>();
  private density: number = 1.9;
  private imeController: inputMethod.InputMethodController = inputMethod.getController();
  private imeAttached: boolean = false;
  private lastKeyboardHeightPx: number = 0;
  private lastTopPx: number = 0;
  private lastBottomPx: number = 0;
  private lastLeftPx: number = 0;
  private lastRightPx: number = 0;
  private isDesktopDevice: boolean = false;

  private getWindow(windowId: number): window.Window | null {
    if (windowId === 0) return this.mainWin;
    return this.subWindows.get(windowId) ?? null;
  }

  onCreate(_want: Want, _launchParam: AbilityConstant.LaunchParam): void {
    let deviceTypeCode = 0;
    try {
      const dt = deviceInfo.deviceType;
      if (dt === '2in1') {
        deviceTypeCode = 2;
        this.isDesktopDevice = true;
      } else if (dt === 'tablet') {
        deviceTypeCode = 1;
        this.isDesktopDevice = true;
      }
    } catch {
      this.isDesktopDevice = false;
    }

    AppStorage.setOrCreate('backdropMode', 0);
    AppStorage.setOrCreate('subBackdropMode', 2);
    AppStorage.setOrCreate('subWindowId', 1);
    AppStorage.setOrCreate('webViewVisible', false);
    AppStorage.setOrCreate('webViewTag', '');
    AppStorage.setOrCreate('webViewUrl', 'about:blank');
    AppStorage.setOrCreate('webViewHtml', '');
    AppStorage.setOrCreate('webViewCmdSeq', 0);
    AppStorage.setOrCreate('webViewCmd', '');
    AppStorage.setOrCreate('mediaSlotTag', '');
    AppStorage.setOrCreate('pcMenuJson', '{"items":[]}');
    AppStorage.setOrCreate('pcTrayId', 0);
    AppStorage.setOrCreate('pcTrayTooltip', 'AwAUI Studio');
    AppStorage.setOrCreate('pcTrayVisible', false);
    AppStorage.setOrCreate('pcTrayMenuJson', '');
    AppStorage.setOrCreate('pcOverlayVisible', false);

    try {
      const defaultDisplay = display.getDefaultDisplaySync();
      this.density = defaultDisplay.densityPixels;
      awaui.setDensity(this.density);
    } catch {
      this.density = 3.5;
      awaui.setDensity(3.5);
    }
    awaui.setDeviceType(deviceTypeCode);

    awaui.registerHostHandlers({
      showKeyboard: (keyboardType: number, enterKeyType: number) => {
        this.attachAndShowKeyboard(keyboardType, enterKeyType);
      },
      hideKeyboard: () => {
        this.detachKeyboard();
      },
      performHaptics: (kind: number) => {
        this.performHaptics(kind);
      },
      applySystemBars: (statusLight: number, navLight: number, visible: number) => {
        if (!this.mainWin) return;
        try {
          this.mainWin.setWindowSystemBarProperties({
            statusBarContentColor: statusLight ? '#FFFFFF' : '#0F172A',
            navigationBarContentColor: navLight ? '#FFFFFF' : '#0F172A'
          });
          this.mainWin.setWindowSystemBarEnable(visible ? ['status', 'navigation'] : []);
        } catch {
        }
      },
      setFullScreen: (fullScreen: number) => {
        if (!this.mainWin) return;
        const win = this.mainWin;
        if (fullScreen) {
          win.maximize(window.MaximizePresentation.ENTER_IMMERSIVE).catch(() => {
            try { win.setWindowSystemBarEnable([]); } catch {}
          });
        } else {
          win.recover().catch(() => {
            try { win.setWindowSystemBarEnable(['status', 'navigation']); } catch {}
          });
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
          pasteboard.getSystemPasteboard().getData().then((data: pasteboard.PasteData) => {
            awaui.onClipboardResult(data.getPrimaryText() ?? '');
          }).catch(() => {
            awaui.onClipboardResult('');
          });
        } catch {
          awaui.onClipboardResult('');
        }
      },
      launchUri: (uri: string) => {
        try { this.context.openLink(uri); } catch {}
      },
      setWindowDecorVisible: (visible: number) => {
        if (!this.mainWin) return;
        const show = visible !== 0;
        try { this.mainWin.setWindowDecorVisible(show); } catch {}
        try { this.mainWin.setWindowTitleMoveEnabled(show); } catch {}
      },
      beginWindowDragMove: () => {
        this.mainWin?.startMoving().catch(() => {});
      },
      beginWindowDragMoveFor: (windowId: number) => {
        const win = this.getWindow(windowId);
        win?.startMoving().catch(() => {});
      },
      minimizeWindow: () => {
        this.mainWin?.minimize().catch(() => {});
      },
      maximizeWindow: () => {
        this.mainWin?.maximize().catch(() => {});
      },
      recoverWindow: () => {
        this.mainWin?.recover().catch(() => {});
      },
      closeWindow: () => {
        this.context.terminateSelf().catch(() => {});
      },
      setWindowBackdrop: (windowId: number, mode: number) => {
        if (windowId > 0) {
          AppStorage.setOrCreate('subBackdropMode', mode);
        }
      },
      setCursor: (cursorShape: number) => {
        if (!this.mainWin) return;
        try {
          const winId = this.mainWin.getWindowProperties().id;
          let style = pointer.PointerStyle.DEFAULT;
          if (cursorShape === 1) style = pointer.PointerStyle.HAND_POINTING;
          else if (cursorShape === 2) style = pointer.PointerStyle.TEXT_CURSOR;
          else if (cursorShape === 3) style = pointer.PointerStyle.CROSS;
          else if (cursorShape === 4) style = pointer.PointerStyle.WEST_EAST;
          else if (cursorShape === 5) style = pointer.PointerStyle.NORTH_SOUTH;
          else if (cursorShape === 8) style = pointer.PointerStyle.MOVE;
          else if (cursorShape === 9) style = pointer.PointerStyle.CURSOR_FORBID;
          pointer.setPointerStyle(winId, style).catch(() => {});
        } catch {
        }
      },
      createSubWindow: (windowId: number, widthDip: number, heightDip: number, backdropMode: number, cornerRadiusDip: number, shadowRadiusPx: number) => {
        this.createAwAUISubWindow(windowId, widthDip, heightDip, backdropMode, cornerRadiusDip, shadowRadiusPx);
      },
      destroySubWindow: (windowId: number) => {
        this.destroyAwAUISubWindow(windowId);
      },
      setWindowCornerRadius: (windowId: number, radiusDip: number) => {
        const win = this.getWindow(windowId);
        if (win && windowId > 0) {
          win.setWindowCornerRadius(Math.max(0, radiusDip)).catch(() => {});
        }
      },
      setWindowShadowRadius: (windowId: number, radiusPx: number) => {
        const win = this.getWindow(windowId);
        if (win && windowId > 0) {
          try { win.setWindowShadowRadius(Math.max(0, radiusPx)); } catch {}
        }
      },
      openFiles: (requestId: number) => {
        try {
          const docPicker = new picker.DocumentViewPicker(this.context);
          const options = new picker.DocumentSelectOptions();
          options.maxSelectNumber = 5;
          docPicker.select(options).then((uris: Array<string>) => {
            awaui.onFilePickerResult(requestId, uris.join('\n'));
          }).catch(() => {
            awaui.onFilePickerResult(requestId, '');
          });
        } catch {
          awaui.onFilePickerResult(requestId, '');
        }
      },
      shareText: (requestId: number, title: string, text: string) => {
        try {
          const data = new systemShare.SharedData({
            utd: utd.UniformDataType.PLAIN_TEXT,
            title: title || 'AwAUI Studio',
            content: text || 'AwAUI HarmonyOS NEXT'
          });
          const controller = new systemShare.ShareController(data);
          controller.show(this.context, {
            previewMode: systemShare.SharePreviewMode.DEFAULT,
            selectionMode: systemShare.SelectionMode.SINGLE
          }).then(() => {
            awaui.onShareResult(requestId, true);
          }).catch(() => {
            awaui.onShareResult(requestId, false);
          });
        } catch {
          awaui.onShareResult(requestId, false);
        }
      },
      createWebView: (webTag: string, initialUrl: string) => {
        AppStorage.setOrCreate('webViewTag', webTag);
        AppStorage.setOrCreate('webViewUrl', initialUrl && initialUrl.length > 0 ? initialUrl : 'about:blank');
        AppStorage.setOrCreate('webViewHtml', '');
        AppStorage.setOrCreate('webViewVisible', true);
      },
      destroyWebView: (_webTag: string) => {
        AppStorage.setOrCreate('webViewVisible', false);
        AppStorage.setOrCreate('webViewTag', '');
      },
      webViewLoadUrl: (_webTag: string, url: string) => {
        AppStorage.setOrCreate('webViewUrl', url);
        AppStorage.setOrCreate('webViewHtml', '');
        const seq: number = (AppStorage.get<number>('webViewCmdSeq') ?? 0) + 1;
        AppStorage.setOrCreate('webViewCmd', 'url');
        AppStorage.setOrCreate('webViewCmdSeq', seq);
      },
      webViewLoadHtml: (_webTag: string, html: string) => {
        AppStorage.setOrCreate('webViewHtml', html);
        const seq: number = (AppStorage.get<number>('webViewCmdSeq') ?? 0) + 1;
        AppStorage.setOrCreate('webViewCmd', 'html');
        AppStorage.setOrCreate('webViewCmdSeq', seq);
      },
      webViewGoBack: (_webTag: string) => {
        const seq: number = (AppStorage.get<number>('webViewCmdSeq') ?? 0) + 1;
        AppStorage.setOrCreate('webViewCmd', 'back');
        AppStorage.setOrCreate('webViewCmdSeq', seq);
      },
      webViewGoForward: (_webTag: string) => {
        const seq: number = (AppStorage.get<number>('webViewCmdSeq') ?? 0) + 1;
        AppStorage.setOrCreate('webViewCmd', 'forward');
        AppStorage.setOrCreate('webViewCmdSeq', seq);
      },
      createVideoSurface: (mediaTag: string, _stretch: number) => {
        AppStorage.setOrCreate('mediaSlotTag', mediaTag);
      },
      updateVideoStretch: (_mediaTag: string, _stretch: number) => {
      },
      destroyVideoSurface: (_mediaTag: string) => {
        AppStorage.setOrCreate('mediaSlotTag', '');
      },
      setWindowMenuBar: (_windowId: number, menuJson: string) => {
        AppStorage.setOrCreate('pcMenuJson', menuJson && menuJson.length > 0 ? menuJson : '{"items":[]}');
      },
      showTrayIcon: (trayId: number, tooltip: string, menuJson: string) => {
        AppStorage.setOrCreate('pcTrayId', trayId);
        AppStorage.setOrCreate('pcTrayTooltip', tooltip);
        AppStorage.setOrCreate('pcTrayVisible', true);
        AppStorage.setOrCreate('pcTrayMenuJson', menuJson ?? '');
      },
      updateTrayIcon: (trayId: number, tooltip: string, visible: boolean, menuJson: string) => {
        AppStorage.setOrCreate('pcTrayId', trayId);
        AppStorage.setOrCreate('pcTrayTooltip', tooltip);
        AppStorage.setOrCreate('pcTrayVisible', visible);
        AppStorage.setOrCreate('pcTrayMenuJson', menuJson ?? '');
      },
      hideTrayIcon: (_trayId: number) => {
        AppStorage.setOrCreate('pcTrayVisible', false);
        AppStorage.setOrCreate('pcTrayMenuJson', '');
      },
      setPcOverlayVisible: (visible: boolean) => {
        AppStorage.setOrCreate('pcOverlayVisible', visible);
      }
    });
  }

  private createAwAUISubWindow(
    windowId: number,
    widthDip: number,
    heightDip: number,
    backdropMode: number,
    cornerRadiusDip: number,
    shadowRadiusPx: number
  ): void {
    if (!this.windowStage) return;
    if (this.subWindows.has(windowId)) {
      this.destroyAwAUISubWindow(windowId);
    }
    AppStorage.setOrCreate('subWindowId', windowId);
    AppStorage.setOrCreate('subBackdropMode', backdropMode);
    const subName = 'awaui_sub_' + windowId;
    this.windowStage.createSubWindow(subName).then((sub: window.Window) => {
      this.subWindows.set(windowId, sub);
      sub.setUIContent('pages/GlassPopup').then(() => {
        try {
          sub.setWindowBackgroundColor('#00000000');
          if (cornerRadiusDip >= 0) sub.setWindowCornerRadius(cornerRadiusDip).catch(() => {});
          if (shadowRadiusPx >= 0) sub.setWindowShadowRadius(shadowRadiusPx);
          sub.enableDrag(true).catch(() => {});
        } catch (e) {
          hilog.warn(0xD00A002, 'AwAUIShowcase', 'SubWindow style warn: %{public}s', JSON.stringify(e));
        }
        const pxW = Math.max(360, Math.round(widthDip * this.density));
        const pxH = Math.max(240, Math.round(heightDip * this.density));
        sub.resize(pxW, pxH).then(() => {
          sub.moveWindowTo(1560, 860).catch(() => {});
          sub.showWindow().catch(() => {});
          hilog.info(0xD00A002, 'AwAUIShowcase', 'C# AwAUI SubWindow %{public}d shown %{public}dx%{public}d', windowId, pxW, pxH);
        }).catch(() => {
          sub.showWindow().catch(() => {});
        });
      }).catch((err: Error) => {
        hilog.warn(0xD00A002, 'AwAUIShowcase', 'SubWindow setUIContent failed: %{public}s', err.message);
      });
    }).catch((err: Error) => {
      hilog.warn(0xD00A002, 'AwAUIShowcase', 'createSubWindow failed: %{public}s', err.message);
    });
  }

  private destroyAwAUISubWindow(windowId: number): void {
    const existing = this.subWindows.get(windowId);
    if (!existing) return;
    this.subWindows.delete(windowId);
    existing.destroyWindow().catch(() => {});
  }

  private attachAndShowKeyboard(keyboardType: number, enterKeyType: number): void {
    const textConfig: inputMethod.TextConfig = {
      inputAttribute: {
        textInputType: keyboardType as inputMethod.TextInputType,
        enterKeyType: enterKeyType as inputMethod.EnterKeyType
      }
    };
    this.imeController.attach(true, textConfig).then(() => {
      if (!this.imeAttached) {
        this.imeAttached = true;
        this.imeController.on('insertText', (text: string) => {
          awaui.imeCommit(text);
        });
        this.imeController.on('deleteLeft', (length: number) => {
          for (let i = 0; i < Math.max(1, length); i++) {
            awaui.imeDeleteBackward();
          }
        });
      }
    }).catch(() => {});
  }

  private detachKeyboard(): void {
    if (!this.imeAttached) return;
    this.imeAttached = false;
    try {
      this.imeController.off('insertText');
      this.imeController.off('deleteLeft');
      this.imeController.detach();
    } catch {}
  }

  private performHaptics(kind: number): void {
    try {
      const duration = kind === 2 ? 28 : kind === 1 ? 18 : 10;
      vibrator.startVibration({ type: 'time', duration: duration }, { id: 0, usage: 'touch' });
    } catch {}
  }

  onWindowStageCreate(windowStage: window.WindowStage): void {
    this.windowStage = windowStage;
    windowStage.loadContent('pages/Index', () => {
      windowStage.getMainWindow().then((mainWin: window.Window) => {
        this.mainWin = mainWin;
        try {
          mainWin.setWindowLayoutFullScreen(true);
          mainWin.setWindowSystemBarProperties({
            statusBarContentColor: '#FFFFFF',
            navigationBarContentColor: '#FFFFFF'
          });
        } catch {}

        if (this.isDesktopDevice) {
          try {
            mainWin.setWindowDecorVisible(false);
            mainWin.setWindowTitleMoveEnabled(false);
            mainWin.setWindowBackgroundColor('#FF0B1120');
          } catch {}
        }

        const updateAvoidArea = () => {
          try {
            const sys = mainWin.getWindowAvoidArea(window.AvoidAreaType.TYPE_SYSTEM);
            const nav = mainWin.getWindowAvoidArea(window.AvoidAreaType.TYPE_NAVIGATION_INDICATOR);
            this.lastLeftPx = Math.max(sys.leftRect.width, nav.leftRect.width);
            this.lastTopPx = Math.max(sys.topRect.height, nav.topRect.height);
            this.lastRightPx = Math.max(sys.rightRect.width, nav.rightRect.width);
            this.lastBottomPx = Math.max(sys.bottomRect.height, nav.bottomRect.height);
            awaui.notifySafeArea(this.lastLeftPx, this.lastTopPx, this.lastRightPx, this.lastBottomPx, this.lastKeyboardHeightPx);
          } catch {}
        };

        updateAvoidArea();
        try {
          mainWin.on('avoidAreaChange', () => updateAvoidArea());
          mainWin.on('keyboardHeightChange', (heightPx: number) => {
            this.lastKeyboardHeightPx = heightPx;
            awaui.notifySafeArea(this.lastLeftPx, this.lastTopPx, this.lastRightPx, this.lastBottomPx, this.lastKeyboardHeightPx);
          });
        } catch {}
      });
    });
  }

  onConfigurationUpdate(newConfig: Configuration): void {
    const prefersDark = newConfig.colorMode === ConfigurationConstant.ColorMode.COLOR_MODE_DARK ? 1 : 0;
    const fontScale = newConfig.fontSizeScale ?? 1.0;
    awaui.notifyConfigChanged(prefersDark, fontScale, 0, 0);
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
