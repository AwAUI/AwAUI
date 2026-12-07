import { createAwAuiRuntime } from './_content/AwAUI.Browser/awaui-boot.js';

const loading = document.getElementById('loading');
const loadingText = document.getElementById('loading-text');

try {
    const runtime = await createAwAuiRuntime();
    const config = runtime.getConfig();
    await runtime.runMain(config.mainAssemblyName, []);
    if (loading) {
        requestAnimationFrame(() => {
            loading.classList.add('hide');
            setTimeout(() => loading.remove(), 220);
        });
    }
} catch (err) {
    console.error('Failed to start AwAUI Shadcn Gallery:', err);
    if (loadingText) {
        loadingText.textContent = 'Failed to load AwAUI runtime. Check console for details.';
    }
}
