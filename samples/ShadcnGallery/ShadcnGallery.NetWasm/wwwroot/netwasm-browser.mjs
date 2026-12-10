// 直接复用 AwAUI.Browser 原始 JS 胶水，补齐 location.search 查询辅助。
export * from '../../../../src/Browser/AwAUI.Browser/wwwroot/awaui-browser.js';

export function getLocationSearch() {
    return typeof location !== 'undefined' && typeof location.search === 'string'
        ? location.search
        : '';
}
