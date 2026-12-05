import uiMaterial from '@ohos.arkui.uiMaterial';

@Entry
@Component
struct GlassPopup {
  @StorageLink('subWindowId') windowId: number = 1;
  @StorageLink('subBackdropMode') mode: number = 2;

  build() {
    Stack() {
      // Native HarmonyOS glass/transparent backdrop layer behind C# AwAUI XComponent(TEXTURE)
      if (this.mode === 1) {
        Column()
          .width('100%')
          .height('100%')
          .borderRadius(24)
          .useEffect(true, EffectType.WINDOW_EFFECT)
      } else if (this.mode === 2) {
        Column()
          .width('100%')
          .height('100%')
          .borderRadius(24)
          .backgroundBlurStyle(BlurStyle.BACKGROUND_THIN, {
            colorMode: ThemeColorMode.DARK,
            adaptiveColor: AdaptiveColor.DEFAULT,
            policy: BlurStyleActivePolicy.ALWAYS_ACTIVE
          })
      } else if (this.mode === 3) {
        Column()
          .width('100%')
          .height('100%')
          .borderRadius(24)
          .backgroundEffect({
            radius: 48,
            saturation: 1.85,
            brightness: 1.05,
            color: '#2A0F172A'
          })
      } else if (this.mode === 4) {
        Column()
          .width('100%')
          .height('100%')
          .borderRadius(24)
          .systemMaterial(new uiMaterial.ImmersiveMaterial({
            style: uiMaterial.ImmersiveStyle.THIN
          }))
      }

      // Real C# AwAUI NativeAOT + OpenGL ES 3.0 rendering surface for this SubWindow!
      XComponent({
        id: 'awaui_win_' + this.windowId,
        type: XComponentType.TEXTURE,
        libraryname: 'awaui_ohos'
      })
        .width('100%')
        .height('100%')
        .backgroundColor(Color.Transparent)
        .focusable(true)
    }
    .width('100%')
    .height('100%')
    .backgroundColor(Color.Transparent)
  }
}
