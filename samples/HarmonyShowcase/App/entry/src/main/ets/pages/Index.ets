import uiMaterial from '@ohos.arkui.uiMaterial';
import web_webview from '@ohos.web.webview';
import awaui from 'libawaui_ohos.so';

interface NativeMenuItemJson {
  id?: number;
  text?: string;
  enabled?: boolean;
  checked?: boolean;
  shortcut?: string;
  separator?: boolean;
  items?: Array<NativeMenuItemJson>;
}

interface NativeMenuTreeJson {
  items?: Array<NativeMenuItemJson>;
}

function parseMenuItems(json: string): Array<NativeMenuItemJson> {
  if (!json || json.length === 0) {
    return [];
  }
  try {
    const parsed = JSON.parse(json) as NativeMenuTreeJson;
    return parsed && parsed.items ? parsed.items : [];
  } catch {
    return [];
  }
}

@Entry
@Component
struct Index {
  @StorageLink('backdropMode') backdropMode: number = 1;
  @StorageLink('webViewVisible') webViewVisible: boolean = false;
  @StorageLink('webViewTag') webViewTag: string = '';
  @StorageLink('webViewUrl') webViewUrl: string = 'about:blank';
  @StorageLink('webViewHtml') webViewHtml: string = '';
  @StorageLink('webViewCmd') webViewCmd: string = '';
  @StorageLink('webViewCmdSeq') @Watch('onWebViewCmdChanged') webViewCmdSeq: number = 0;
  @StorageLink('mediaSlotTag') mediaSlotTag: string = '';
  @StorageLink('pcMenuJson') pcMenuJson: string = '{"items":[]}';
  @StorageLink('pcTrayId') pcTrayId: number = 0;
  @StorageLink('pcTrayTooltip') pcTrayTooltip: string = 'AwAUI Studio';
  @StorageLink('pcTrayVisible') pcTrayVisible: boolean = false;
  @StorageLink('pcTrayMenuJson') pcTrayMenuJson: string = '';
  @StorageLink('pcOverlayVisible') pcOverlayVisible: boolean = false;

  @State webTitle: string = 'ArkWeb 预览';
  private webController: web_webview.WebviewController = new web_webview.WebviewController();
  private webControllerAttached: boolean = false;

  onWebViewCmdChanged(): void {
    if (!this.webControllerAttached) {
      return;
    }
    try {
      if (this.webViewCmd === 'html' && this.webViewHtml.length > 0) {
        this.webController.loadData(this.webViewHtml, 'text/html', 'UTF-8', 'https://awaui.local/', '');
      } else if (this.webViewCmd === 'url' && this.webViewUrl.length > 0) {
        this.webController.loadUrl(this.webViewUrl);
      } else if (this.webViewCmd === 'back' && this.webController.accessBackward()) {
        this.webController.backward();
      } else if (this.webViewCmd === 'forward' && this.webController.accessForward()) {
        this.webController.forward();
      }
    } catch {
    }
  }

  onBackPress(): boolean {
    if (this.webViewVisible) {
      awaui.onWebViewClosedFromHost();
      return true;
    }
    if (this.mediaSlotTag.length > 0) {
      awaui.onMediaClosedFromHost();
      return true;
    }
    return awaui.handleBackPress();
  }

  private buildMenuElements(items: Array<NativeMenuItemJson>, isTray: boolean): Array<MenuElement> {
    const elements: Array<MenuElement> = [];
    for (let i = 0; i < items.length; i++) {
      const item = items[i];
      if (item.separator) {
        continue;
      }
      const id = item.id ?? 0;
      const enabled = item.enabled !== false;
      const prefix = item.checked === true ? '✓ ' : (item.checked === false ? '○ ' : '');
      const shortcutSuffix = item.shortcut && item.shortcut.length > 0 ? `  (${item.shortcut})` : '';
      const label = `${prefix}${item.text ?? ''}${shortcutSuffix}`;
      elements.push({
        value: label,
        enabled: enabled,
        action: () => {
          if (isTray) {
            awaui.onTrayMenuItemClicked(this.pcTrayId, id);
          } else {
            awaui.onMenuItemClicked(0, id);
          }
        }
      });
    }
    return elements;
  }

  build() {
    Stack({ alignContent: Alignment.TopStart }) {
      // Dedicated native backdrop layer beneath the alpha-composited XComponent(TEXTURE)
      if (this.backdropMode === 1) {
        Column()
          .width('100%')
          .height('100%')
          .useEffect(true, EffectType.WINDOW_EFFECT)
      } else if (this.backdropMode === 2) {
        Column()
          .width('100%')
          .height('100%')
          .backgroundBlurStyle(BlurStyle.BACKGROUND_THIN, {
            colorMode: ThemeColorMode.SYSTEM,
            adaptiveColor: AdaptiveColor.DEFAULT,
            policy: BlurStyleActivePolicy.FOLLOWS_WINDOW_ACTIVE_STATE
          })
      } else if (this.backdropMode === 3) {
        Column()
          .width('100%')
          .height('100%')
          .backgroundEffect({
            radius: 48,
            saturation: 1.85,
            brightness: 1.05,
            color: '#1AFFFFFF'
          })
      } else if (this.backdropMode === 4) {
        Column()
          .width('100%')
          .height('100%')
          .systemMaterial(new uiMaterial.ImmersiveMaterial({
            style: uiMaterial.ImmersiveStyle.THIN
          }))
      }

      XComponent({
        id: 'awaui_showcase_surface',
        type: XComponentType.TEXTURE,
        libraryname: 'awaui_ohos'
      })
        .width('100%')
        .height('100%')
        .backgroundColor(Color.Transparent)
        .focusable(true)
        .defaultFocus(true)

      // HarmonyOS PC Native Menu Bar & System Tray Overlay (toggled from Tab 3)
      if (this.pcOverlayVisible) {
        Row({ space: 8 }) {
          Text('PC 原生菜单栏')
            .fontSize(12)
            .fontWeight(FontWeight.Bold)
            .fontColor('#38BDF8')

          ForEach(parseMenuItems(this.pcMenuJson), (topItem: NativeMenuItemJson) => {
            Button(topItem.text ?? '')
              .type(ButtonType.Normal)
              .fontSize(12)
              .height(28)
              .borderRadius(8)
              .backgroundColor('#1E293B')
              .fontColor('#F8FAFC')
              .padding({ left: 10, right: 10 })
              .bindMenu(this.buildMenuElements(topItem.items ?? [], false))
          }, (topItem: NativeMenuItemJson) => String(topItem.id ?? topItem.text ?? ''))

          if (this.pcTrayVisible) {
            Button(`托盘 · ${this.pcTrayTooltip}`)
              .type(ButtonType.Normal)
              .fontSize(12)
              .height(28)
              .borderRadius(8)
              .backgroundColor('#0369A1')
              .fontColor('#FFFFFF')
              .padding({ left: 10, right: 10 })
              .onClick(() => {
                awaui.onTrayClicked(this.pcTrayId);
              })

            Button('托盘菜单 ▾')
              .type(ButtonType.Normal)
              .fontSize(12)
              .height(28)
              .borderRadius(8)
              .backgroundColor('#0F766E')
              .fontColor('#FFFFFF')
              .padding({ left: 10, right: 10 })
              .bindMenu(this.buildMenuElements(parseMenuItems(this.pcTrayMenuJson), true))
          }

          Button('×')
            .type(ButtonType.Normal)
            .fontSize(13)
            .height(28)
            .width(28)
            .borderRadius(8)
            .backgroundColor('#334155')
            .fontColor('#E2E8F0')
            .onClick(() => {
              this.pcOverlayVisible = false;
            })
        }
        .padding({ left: 12, right: 10, top: 8, bottom: 8 })
        .borderRadius(12)
        .backgroundColor('#E60F172A')
        .border({ width: 1, color: '#38BDF8' })
        .shadow({ radius: 18, color: '#66000000', offsetX: 0, offsetY: 6 })
        .position({ x: 230, y: 52 })
        .zIndex(30)
      }

      // Embedded ArkWeb Overlay Slot (toggled from Tab 3)
      if (this.webViewVisible) {
        Column() {
          Row({ space: 8 }) {
            Text(`ArkWeb · ${this.webTitle}`)
              .fontSize(13)
              .fontWeight(FontWeight.Bold)
              .fontColor('#F8FAFC')
              .layoutWeight(1)
              .maxLines(1)

            Button('后退')
              .fontSize(11)
              .height(26)
              .backgroundColor('#1E293B')
              .fontColor('#E2E8F0')
              .onClick(() => {
                try {
                  if (this.webController.accessBackward()) this.webController.backward();
                } catch {
                }
              })

            Button('关闭')
              .fontSize(11)
              .height(26)
              .backgroundColor('#DC2626')
              .fontColor('#FFFFFF')
              .onClick(() => {
                this.webControllerAttached = false;
                awaui.onWebViewClosedFromHost();
              })
          }
          .width('100%')
          .padding({ left: 12, right: 10, top: 8, bottom: 8 })
          .backgroundColor('#0F172A')

          Web({ src: this.webViewUrl, controller: this.webController })
            .width('100%')
            .layoutWeight(1)
            .javaScriptAccess(true)
            .domStorageAccess(true)
            .onControllerAttached(() => {
              this.webControllerAttached = true;
              awaui.onWebViewAttached(this.webViewTag);
              if (this.webViewHtml.length > 0) {
                try {
                  this.webController.loadData(this.webViewHtml, 'text/html', 'UTF-8', 'https://awaui.local/', '');
                } catch {
                }
              }
            })
            .onTitleReceive((event) => {
              if (event && event.title) {
                this.webTitle = event.title;
                awaui.onWebViewTitle(this.webViewTag, event.title);
              }
            })
            .onPageEnd((event) => {
              const url = event && event.url ? event.url : this.webViewUrl;
              let canBack = false;
              let canForward = false;
              try {
                canBack = this.webController.accessBackward();
                canForward = this.webController.accessForward();
              } catch {
              }
              awaui.onWebViewNavDone(this.webViewTag, url, true, canBack, canForward);
            })
        }
        .width(520)
        .height(340)
        .borderRadius(14)
        .clip(true)
        .backgroundColor('#0F172A')
        .border({ width: 1, color: '#38BDF8' })
        .shadow({ radius: 24, color: '#88000000', offsetX: 0, offsetY: 8 })
        .position({ x: 240, y: 110 })
        .zIndex(20)
      }

      // Embedded AVPlayer XComponent Video Surface Slot (toggled from Tab 3)
      if (this.mediaSlotTag.length > 0) {
        Column() {
          Row({ space: 8 }) {
            Text(`AVPlayer XComponent · ${this.mediaSlotTag}`)
              .fontSize(12)
              .fontWeight(FontWeight.Bold)
              .fontColor('#34D399')
              .layoutWeight(1)

            Button('关闭')
              .fontSize(11)
              .height(24)
              .backgroundColor('#DC2626')
              .fontColor('#FFFFFF')
              .onClick(() => {
                awaui.onMediaClosedFromHost();
              })
          }
          .width('100%')
          .padding({ left: 10, right: 8, top: 6, bottom: 6 })
          .backgroundColor('#0F172A')

          XComponent({
            id: this.mediaSlotTag,
            type: XComponentType.SURFACE,
            libraryname: 'awaui_ohos'
          })
            .width('100%')
            .layoutWeight(1)
            .backgroundColor('#020617')
        }
        .width(340)
        .height(210)
        .borderRadius(14)
        .clip(true)
        .backgroundColor('#020617')
        .border({ width: 1, color: '#34D399' })
        .shadow({ radius: 20, color: '#88000000', offsetX: 0, offsetY: 8 })
        .position({ x: 240, y: 470 })
        .zIndex(21)
      }
    }
    .width('100%')
    .height('100%')
    .backgroundColor(this.backdropMode === 0 ? '#0b1120' : Color.Transparent)
  }
}
