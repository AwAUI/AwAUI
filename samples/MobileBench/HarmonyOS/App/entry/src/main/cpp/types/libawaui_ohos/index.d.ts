export const setConfig: (density: number, backendMode: number, outputDir: string) => void;
export const notifySafeArea: (leftPx: number, topPx: number, rightPx: number, bottomPx: number, keyboardHeightPx: number) => void;
export const notifyLifecycle: (state: number) => void;
export const notifyMemoryLevel: (level: number) => void;
export const handleBackPress: () => boolean;
export const drainDispatcher: () => number;
