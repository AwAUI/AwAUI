import uniformTypeDescriptor from '@ohos.data.uniformTypeDescriptor';
import unifiedDataChannel from '@ohos.data.unifiedDataChannel';
import awaui from 'libawaui_ohos.so';

// OhosWindowBackdrop 枚举值（需与 AwAUI.HarmonyOS.OhosWindowBackdrop 保持一致）
const BACKDROP_NONE = 0;
const BACKDROP_WINDOW_EFFECT = 1;
const BACKDROP_THIN_GLASS = 2;
const BACKDROP_REGULAR_GLASS = 3;
const BACKDROP_THICK_GLASS = 4;
const BACKDROP_ULTRA_THICK_GLASS = 5;
const BACKDROP_IMMERSIVE_GLASS = 6;

// AwAUI.Platform.DragDropEffects 位掩码
const DRAG_EFFECT_COPY_MOVE = 1 | 2;

// AwAUI.HarmonyOS.OhosTextMenuAction 枚举值
const TEXT_MENU_CUT = 0;
const TEXT_MENU_COPY = 1;
const TEXT_MENU_PASTE = 2;
const TEXT_MENU_SELECT_ALL = 3;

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

interface NativeViewSlotState {
  key: string;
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
  focused: boolean;
  renderScale: number;
}

interface ExtractedDragPayload {
  text: string;
  html: string;
  files: string;
}

function extractDragPayload(event?: DragEvent): ExtractedDragPayload {
  let text = '';
  let html = '';
  const files: Array<string> = [];

  if (!event) {
    return { text, html, files: '' };
  }

  try {
    const unifiedData = event.getData();
    if (!unifiedData) {
      return { text, html, files: '' };
    }
    const records = unifiedData.getRecords();
    for (let i = 0; i < records.length; i++) {
      const rec = records[i];
      const type = rec.getType();
      if (type === uniformTypeDescriptor.UniformDataType.PLAIN_TEXT) {
        const plain = rec as unifiedDataChannel.PlainText;
        if (!text && plain.textContent) {
          text = plain.textContent;
        }
      } else if (type === uniformTypeDescriptor.UniformDataType.HTML) {
        const htmlRec = rec as unifiedDataChannel.HTML;
        if (!html && htmlRec.htmlContent) {
          html = htmlRec.htmlContent;
        }
        if (!text && htmlRec.plainContent) {
          text = htmlRec.plainContent;
        }
      } else if (type === uniformTypeDescriptor.UniformDataType.HYPERLINK) {
        const linkRec = rec as unifiedDataChannel.Hyperlink;
        if (!text && linkRec.url) {
          text = linkRec.url;
        }
      } else if (
        type === uniformTypeDescriptor.UniformDataType.FILE ||
        type === uniformTypeDescriptor.UniformDataType.IMAGE ||
        type === uniformTypeDescriptor.UniformDataType.VIDEO ||
        type === uniformTypeDescriptor.UniformDataType.AUDIO
      ) {
        const fileRec = rec as unifiedDataChannel.File;
        if (fileRec.uri && fileRec.uri.length > 0) {
          files.push(fileRec.uri);
        }
      }
    }
  } catch {
  }

  return { text, html, files: files.join('\n') };
}

@Component
struct NativeViewSlotContainer {
  @Prop slot: NativeViewSlotState;

  private isRenderable(): boolean {
    return this.slot.isVisible
      && this.slot.width > 0
      && this.slot.height > 0
      && this.slot.clipWidth > 0
      && this.slot.clipHeight > 0;
  }

  build() {
    Stack({ alignContent: Alignment.TopStart }) {
      // 应用可在此处按 this.slot.tag 挂载原生 ArkUI 组件（如 Web / Map / Video / NodeContainer），
      // 保持 slot.key 稳定以确保移动/缩放/裁剪时不重建底层 Web 实例
      Column() {
      }
      .id(`awaui_native_view_${this.slot.key}`)
      .focusable(true)
      .width(this.slot.width)
      .height(this.slot.height)
      .position({
        x: this.slot.x - this.slot.clipX,
        y: this.slot.y - this.slot.clipY
      })
    }
    .width(this.slot.clipWidth)
    .height(this.slot.clipHeight)
    .position({
      x: this.slot.clipX,
      y: this.slot.clipY
    })
    .borderRadius({
      topLeft: this.slot.radiusTopLeft,
      topRight: this.slot.radiusTopRight,
      bottomRight: this.slot.radiusBottomRight,
      bottomLeft: this.slot.radiusBottomLeft
    })
    .clip(true)
    .zIndex(this.slot.zOrder + 1)
    .visibility(this.isRenderable() ? Visibility.Visible : Visibility.None)
  }
}

@Entry
@Component
struct Index {
  @StorageProp('awaui_transparent') transparentBg: boolean = false;
  @StorageProp('awaui_backdrop') backdropMode: number = BACKDROP_NONE;
  @StorageProp('awaui_density') density: number = 3.0;
  @StorageProp('nativeViewSlots') nativeViewSlots: Array<NativeViewSlotState> = [];
  @StorageProp('textEditMenu') textEditMenu: TextEditMenuState = {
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

  onBackPress(): boolean {
    if (this.textEditMenu.visible) {
      this.dismissTextEditMenu();
      return true;
    }
    return awaui.handleBackPress();
  }

  private dismissTextEditMenu(): void {
    AppStorage.setOrCreate('textEditMenu', {
      visible: false,
      x: 0,
      y: 0,
      w: 0,
      h: 0,
      canCut: false,
      canCopy: false,
      canPaste: false,
      canSelectAll: false
    });
  }

  private triggerTextMenuAction(action: number): void {
    awaui.imeTextMenuAction(action);
    this.dismissTextEditMenu();
  }

  private syncSurfaceScreenOrigin(): void {
    try {
      const rect = this.getUIContext().getComponentUtils().getRectangleById('awaui_surface');
      if (rect && rect.screenOffset && Number.isFinite(rect.screenOffset.x) && Number.isFinite(rect.screenOffset.y)) {
        awaui.setSurfaceScreenOrigin(rect.screenOffset.x, rect.screenOffset.y);
      }
    } catch {
    }
  }

  private resolveBlurStyle(): BlurStyle {
    switch (this.backdropMode) {
      case BACKDROP_THIN_GLASS:
        return BlurStyle.Thin;
      case BACKDROP_REGULAR_GLASS:
        return BlurStyle.Regular;
      case BACKDROP_THICK_GLASS:
        return BlurStyle.Thick;
      case BACKDROP_ULTRA_THICK_GLASS:
        return BlurStyle.BACKGROUND_ULTRA_THICK;
      case BACKDROP_IMMERSIVE_GLASS:
        // API 15+ 沉浸式玻璃材质可替换为 ImmersiveMaterial 效果
        return BlurStyle.COMPONENT_ULTRA_THICK;
      default:
        return BlurStyle.NONE;
    }
  }

  build() {
    Stack({ alignContent: Alignment.TopStart }) {
      XComponent({
        id: 'awaui_surface',
        type: XComponentType.SURFACE,
        libraryname: 'awaui_ohos'
      })
        .id('awaui_surface')
        .width('100%')
        .height('100%')
        .focusable(true)
        .defaultFocus(true)
        .focusOnTouch(true)
        .onFocus(() => {
          this.syncSurfaceScreenOrigin();
          awaui.notifyFocusChanged(true);
        })
        .onBlur(() => {
          awaui.notifyFocusChanged(false);
        })
        .onAreaChange(() => {
          this.syncSurfaceScreenOrigin();
        })
        .allowDrop([
          uniformTypeDescriptor.UniformDataType.PLAIN_TEXT,
          uniformTypeDescriptor.UniformDataType.HTML,
          uniformTypeDescriptor.UniformDataType.HYPERLINK,
          uniformTypeDescriptor.UniformDataType.FILE,
          uniformTypeDescriptor.UniformDataType.IMAGE
        ])
        .onDragEnter((event?: DragEvent) => {
          const scale = this.density > 0 ? this.density : 3.0;
          const xPx = event ? event.getWindowX() * scale : 0;
          const yPx = event ? event.getWindowY() * scale : 0;
          const payload = extractDragPayload(event);
          const effect: number = awaui.notifyDragEnter(
            xPx,
            yPx,
            payload.text,
            payload.html,
            payload.files,
            DRAG_EFFECT_COPY_MOVE,
            0
          );
          if (event) {
            event.setResult(effect !== 0 ? DragResult.DRAG_SUCCESSFUL : DragResult.DRAG_FAILED);
          }
        })
        .onDragMove((event?: DragEvent) => {
          const scale = this.density > 0 ? this.density : 3.0;
          const xPx = event ? event.getWindowX() * scale : 0;
          const yPx = event ? event.getWindowY() * scale : 0;
          const effect: number = awaui.notifyDragOver(xPx, yPx, DRAG_EFFECT_COPY_MOVE, 0);
          if (event) {
            event.setResult(effect !== 0 ? DragResult.DRAG_SUCCESSFUL : DragResult.DRAG_FAILED);
          }
        })
        .onDragLeave((_event?: DragEvent) => {
          awaui.notifyDragLeave();
        })
        .onDrop((event?: DragEvent) => {
          const scale = this.density > 0 ? this.density : 3.0;
          const xPx = event ? event.getWindowX() * scale : 0;
          const yPx = event ? event.getWindowY() * scale : 0;
          const payload = extractDragPayload(event);
          const effect: number = awaui.notifyDragDrop(
            xPx,
            yPx,
            payload.text,
            payload.html,
            payload.files,
            DRAG_EFFECT_COPY_MOVE,
            0
          );
          if (event) {
            event.setResult(effect !== 0 ? DragResult.DRAG_SUCCESSFUL : DragResult.DRAG_FAILED);
          }
        })

      // NativeViewHost 槽位覆盖层（定位 + 祖先 overflow 裁剪 + 四角圆角 + zOrder）
      // 使用独立子组件 + 几何指纹 key 变体或 @Prop 传递，避免 ForEach 因静态 key 缓存跳过位置/可见性更新，同时严格尊重空裁剪盒
      ForEach(this.nativeViewSlots, (slot: NativeViewSlotState) => {
        NativeViewSlotContainer({ slot: slot })
      }, (slot: NativeViewSlotState) => slot.key)

      if (this.textEditMenu.visible) {
        Row({ space: 4 }) {
          if (this.textEditMenu.canCut) {
            Button('剪切')
              .type(ButtonType.Normal)
              .focusable(false)
              .fontSize(13)
              .backgroundColor(Color.Transparent)
              .fontColor('#111827')
              .padding({ left: 10, right: 10, top: 6, bottom: 6 })
              .onClick(() => this.triggerTextMenuAction(TEXT_MENU_CUT))
          }
          if (this.textEditMenu.canCopy) {
            Button('复制')
              .type(ButtonType.Normal)
              .focusable(false)
              .fontSize(13)
              .backgroundColor(Color.Transparent)
              .fontColor('#111827')
              .padding({ left: 10, right: 10, top: 6, bottom: 6 })
              .onClick(() => this.triggerTextMenuAction(TEXT_MENU_COPY))
          }
          if (this.textEditMenu.canPaste) {
            Button('粘贴')
              .type(ButtonType.Normal)
              .focusable(false)
              .fontSize(13)
              .backgroundColor(Color.Transparent)
              .fontColor('#111827')
              .padding({ left: 10, right: 10, top: 6, bottom: 6 })
              .onClick(() => this.triggerTextMenuAction(TEXT_MENU_PASTE))
          }
          if (this.textEditMenu.canSelectAll) {
            Button('全选')
              .type(ButtonType.Normal)
              .focusable(false)
              .fontSize(13)
              .backgroundColor(Color.Transparent)
              .fontColor('#111827')
              .padding({ left: 10, right: 10, top: 6, bottom: 6 })
              .onClick(() => this.triggerTextMenuAction(TEXT_MENU_SELECT_ALL))
          }
        }
        .padding(4)
        .borderRadius(10)
        .backgroundColor('#F8FAFC')
        .shadow({ radius: 12, color: '#33000000', offsetX: 0, offsetY: 4 })
        .position({
          x: Math.max(8, this.textEditMenu.x),
          y: Math.max(8, this.textEditMenu.y - 44)
        })
      }
    }
    .width('100%')
    .height('100%')
    .backgroundColor(this.transparentBg || this.backdropMode !== BACKDROP_NONE ? Color.Transparent : '#FFFFFF')
    .useEffect(this.backdropMode === BACKDROP_WINDOW_EFFECT, EffectType.WINDOW_EFFECT)
    .backgroundBlurStyle(
      this.backdropMode >= BACKDROP_THIN_GLASS ? this.resolveBlurStyle() : BlurStyle.NONE
    )
  }
}
