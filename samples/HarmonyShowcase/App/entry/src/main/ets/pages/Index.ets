import uiMaterial from '@ohos.arkui.uiMaterial';
import awaui from 'libawaui_ohos.so';

@Entry
@Component
struct Index {
  @StorageLink('backdropMode') backdropMode: number = 1;

  onBackPress(): boolean {
    return awaui.handleBackPress();
  }

  build() {
    Stack() {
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
    }
    .width('100%')
    .height('100%')
    .backgroundColor(this.backdropMode === 0 ? '#0b1120' : Color.Transparent)
  }
}
