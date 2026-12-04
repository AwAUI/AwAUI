export interface HostHandlers {
  showKeyboard: (keyboardType: number, enterKeyType: number) => void;
  hideKeyboard: () => void;
  performHaptics: (kind: number) => void;
  applySystemBars: (statusLight: number, navLight: number, visible: number) => void;
  setFullScreen: (fullScreen: number) => void;
  setClipboard: (text: string) => void;
  getClipboard: () => void;
  launchUri: (uri: string) => void;
}

export const setDensity: (density: number) => void;
export const registerHostHandlers: (handlers: HostHandlers) => void;
export const notifySafeArea: (leftPx: number, topPx: number, rightPx: number, bottomPx: number, keyboardHeightPx: number) => void;
export const notifyLifecycle: (state: number) => void;
export const notifyMemoryLevel: (level: number) => void;
export const handleBackPress: () => boolean;
export const imeCommit: (text: string) => boolean;
export const imeDeleteBackward: () => boolean;
export const onClipboardResult: (text: string) => void;
export const selectTab: (tabIndex: number) => void;
