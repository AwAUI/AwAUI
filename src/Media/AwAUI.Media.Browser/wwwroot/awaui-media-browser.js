const registry = globalThis.__awauiNativeViews ??= new Map();
const players = new Map();
let notify;

export async function init() {
    if (notify) return;
    const exports = await globalThis.getDotnetRuntime(0).getAssemblyExports('AwAUI.Media.Browser');
    notify = exports.AwAUI.Media.Browser.BrowserPlayer.Notify;
}

export function create(video) {
    const id = globalThis.__awauiNativeViewSeq = (globalThis.__awauiNativeViewSeq | 0) + 1;
    const element = document.createElement(video ? 'video' : 'audio');
    element.playsInline = true;
    element.preload = 'auto';
    element.style.cssText = 'width:100%;height:100%;object-fit:contain;display:block';
    const state = { element, stopped: false, generation: 0 };
    players.set(id, state);
    if (video) registry.set(id, element);
    const send = state.send = (name, a = 0, b = 0, text = '') => {
        if (players.has(id) && element.hasAttribute('src')) notify(id, name, a, b, text);
    };
    const seconds = n => Number.isFinite(n) && n > 0 && n < 9e11 ? n : 0;
    const duration = () => seconds(element.duration);
    const size = () => send('size', element.videoWidth, element.videoHeight);
    element.onloadedmetadata = () => {
        send('duration', duration());
        if (video) size();
        send('ready');
    };
    if (video) element.onresize = size;
    element.ondurationchange = () => send('duration', duration());
    element.ontimeupdate = () => send('time', seconds(element.currentTime), duration());
    element.onwaiting = () => send('buffer', 1);
    element.oncanplay = () => send('buffer', 0, 1);
    element.onplaying = () => { if (!element.paused) send('playing'); };
    element.onpause = () => { if (element.paused && !element.ended && !state.stopped) send('paused'); };
    element.onended = () => send('ended');
    element.onerror = () => send('error', element.error?.code ?? 0, 0, element.error?.message || 'Media load failed');
    return id;
}

export function command(id, action, value, text) {
    const state = players.get(id);
    if (!state) return;
    const el = state.element;
    try {
        switch (action) {
            case 'open':
                state.generation++;
                state.stopped = false;
                el.src = text;
                el.load();
                break;
            case 'play': {
                state.stopped = false;
                const generation = ++state.generation;
                el.play().catch(error => {
                    if (generation === state.generation) state.send('error', 0, 0, error.message);
                });
                break;
            }
            case 'pause': state.generation++; el.pause(); break;
            case 'stop':
                state.generation++;
                state.stopped = true;
                el.pause();
                el.currentTime = 0;
                state.send('stopped');
                break;
            case 'seek': el.currentTime = value; break;
            case 'volume': el.volume = value; break;
            case 'muted': el.muted = !!value; break;
            case 'loop': el.loop = !!value; break;
            case 'rate': el.defaultPlaybackRate = el.playbackRate = value; break;
            case 'fit': el.style.objectFit = text; break;
            case 'reset':
            case 'dispose':
                state.generation++;
                if (action === 'dispose') {
                    players.delete(id);
                    registry.delete(id);
                    el.remove();
                }
                el.pause();
                el.removeAttribute('src');
                el.load();
                break;
        }
    } catch (error) {
        state.send('error', 0, 0, error.message);
    }
}
