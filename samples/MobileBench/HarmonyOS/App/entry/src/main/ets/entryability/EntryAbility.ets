import UIAbility from '@ohos.app.ability.UIAbility';
import AbilityConstant from '@ohos.app.ability.AbilityConstant';
import Want from '@ohos.app.ability.Want';
import window from '@ohos.window';
import display from '@ohos.display';
import awaui from 'libawaui_ohos.so';

const LIFECYCLE_ACTIVE = 1;
const LIFECYCLE_BACKGROUND = 3;
const LIFECYCLE_FOREGROUND = 4;

export default class EntryAbility extends UIAbility {
  private lastKeyboardHeightPx: number = 0;
  private lastTopPx: number = 0;
  private lastBottomPx: number = 0;
  private lastLeftPx: number = 0;
  private lastRightPx: number = 0;

  onCreate(want: Want, _launchParam: AbilityConstant.LaunchParam): void {
    const defaultDisplay = display.getDefaultDisplaySync();
    let backendMode = 0;
    if (want.parameters && want.parameters['backend'] === 'software') {
      backendMode = 1;
    }
    awaui.setConfig(defaultDisplay.densityPixels, backendMode, this.context.filesDir);
  }

  onWindowStageCreate(windowStage: window.WindowStage): void {
    windowStage.loadContent('pages/Index', () => {
      windowStage.getMainWindow().then((mainWin: window.Window) => {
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
    awaui.notifyLifecycle(LIFECYCLE_BACKGROUND);
  }

  onMemoryLevel(level: AbilityConstant.MemoryLevel): void {
    awaui.notifyMemoryLevel(level as number);
  }
}
