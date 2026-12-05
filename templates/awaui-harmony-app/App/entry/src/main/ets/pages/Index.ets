import awaui from 'libawaui_ohos.so';

// AwAUIHarmonyApp XComponent 宿主页面
@Entry
@Component
struct Index {
  onBackPress(): boolean {
    return awaui.handleBackPress();
  }

  build() {
    Stack() {
      XComponent({
        id: 'awaui_surface',
        type: XComponentType.SURFACE,
        libraryname: 'awaui_ohos'
      })
        .width('100%')
        .height('100%')
        .focusable(true)
        .defaultFocus(true)
    }
    .width('100%')
    .height('100%')
    .backgroundColor('#0F172A')
  }
}
