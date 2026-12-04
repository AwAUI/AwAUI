import UIAbility from '@ohos.app.ability.UIAbility';
import AbilityConstant from '@ohos.app.ability.AbilityConstant';
import Want from '@ohos.app.ability.Want';
import window from '@ohos.window';
import display from '@ohos.display';
import inputMethod from '@ohos.inputMethod';
import pasteboard from '@ohos.pasteboard';
import vibrator from '@ohos.vibrator';
import awaui from 'libawaui_ohos.so';

const LIFECYCLE_ACTIVE = 1;
const LIFECYCLE_BACKGROUND = 3;
const LIFECYCLE_FOREGROUND = 4;

export default class EntryAbility extends UIAbility {
  private mainWin: window.Window | null = null;
  private imeController: inputMethod.InputMethodController = inputMethod.getController();
  private imeAttached: boolean = false;
  private lastKeyboardHeightPx: number = 0;
  private lastTopPx: number = 0;
  private lastBottomPx: number = 0;
  private lastLeftPx: number = 0;
  private lastRightPx: number = 0;

  onCreate(_want: Want, _launchParam: AbilityConstant.LaunchParam): void {
    try {
      const defaultDisplay = display.getDefaultDisplaySync();
      awaui.setDensity(defaultDisplay.densityPixels);
    } catch {
      awaui.setDensity(3.5);
    }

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
        try {
          this.context.openLink(uri);
        } catch {
        }
      }
    });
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
    }).catch(() => {
    });
  }

  private detachKeyboard(): void {
    if (!this.imeAttached) return;
    this.imeAttached = false;
    try {
      this.imeController.off('insertText');
      this.imeController.off('deleteLeft');
      this.imeController.detach();
    } catch {
    }
  }

  private performHaptics(kind: number): void {
    try {
      const duration = kind === 2 ? 28 : kind === 1 ? 18 : 10;
      vibrator.startVibration(
        { type: 'time', duration: duration },
        { id: 0, usage: 'touch' }
      );
    } catch {
    }
  }

  onWindowStageCreate(windowStage: window.WindowStage): void {
    windowStage.loadContent('pages/Index', () => {
      windowStage.getMainWindow().then((mainWin: window.Window) => {
        this.mainWin = mainWin;
        try {
          mainWin.setWindowLayoutFullScreen(true);
          mainWin.setWindowSystemBarProperties({
            statusBarContentColor: '#FFFFFF',
            navigationBarContentColor: '#FFFFFF'
          });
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
