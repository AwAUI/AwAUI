// dotnet publish samples/ControlCatalog/ControlCatalog.Browser -c Release -o <output>
// node file-input-smoke.mjs <output>/wwwroot <chromium-executable>
import { mkdirSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, resolve } from 'node:path';
import { startStaticServer, launchBrowser, openPage, delay } from './cdp.mjs';

const [, , root, executable] = process.argv;
if (!root || !executable) throw new Error('Expected the ControlCatalog wwwroot and Chromium executable paths.');

const scratch = mkdtempSync(join(tmpdir(), 'awaui-file-input-'));
const folder = join(scratch, 'batch');
mkdirSync(join(folder, 'nested'), { recursive: true });
const files = [join(folder, 'a.pdf'), join(folder, 'nested', 'b.png'), join(scratch, 'c.jpg')];
const rejected = join(scratch, 'note.txt');
const extra = join(scratch, 'extra.pdf');
const oversized = join(scratch, 'large.pdf');
for (const file of [...files, rejected, extra]) writeFileSync(file, 'sample');
writeFileSync(oversized, Buffer.alloc(5 * 1024 * 1024 + 1));

const server = await startStaticServer(resolve(root));
let browser, page;
const errors = [];
try {
    browser = await launchBrowser(executable, { scale: 1, width: 1180, height: 780 });
    page = await openPage(browser.httpBase);
    page.on('Runtime.exceptionThrown', ({ exceptionDetails: e }) => errors.push(e.exception?.description ?? e.text));
    await page.send('Runtime.enable');
    await page.send('Page.enable');
    await page.send('Page.navigate', { url: server.url + '?renderer=software' });

    // Inspect the semantic tree produced by C#, not the transient DOM file picker.
    async function waitFor(label) {
        for (let i = 0; i < 160; i++) {
            if (errors.length) throw new Error(errors.join('\n'));
            const found = await page.eval(`Array.from(document.querySelectorAll('[data-awaui-id]')).some(el =>
                (el.getAttribute('aria-label') || el.innerText || el.textContent).includes(${JSON.stringify(label)}))`)
                .catch(() => false);
            if (found) {
                console.log('PASS', label);
                return;
            }
            await delay(100);
        }
        throw new Error('Missing accessible label ' + label);
    }

    const mouse = (type, x, y, buttons = 0, button = 'none') =>
        page.send('Input.dispatchMouseEvent', { type, x, y, buttons, button, clickCount: button === 'left' ? 1 : 0 });
    async function click(x, y) {
        await mouse('mouseMoved', x, y);
        await mouse('mousePressed', x, y, 1, 'left');
        await mouse('mouseReleased', x, y, 0, 'left');
    }
    async function drop(paths, x) {
        // A script-created DataTransfer defaults to effectAllowed=none in Chromium.
        const data = { items: [], files: Array.isArray(paths) ? paths : [paths], dragOperationsMask: 1 };
        for (const type of ['dragEnter', 'dragOver', 'drop'])
            await page.send('Input.dispatchDragEvent', { type, x, y: 190, data });
    }

    await waitFor('Inputs & Progress');
    await click(110, 129);
    await waitFor('Upload files');
    await mouse('mouseMoved', 1040, 130);
    await mouse('mousePressed', 1040, 130, 1, 'left');
    await mouse('mouseMoved', 980, 147, 1);
    await mouse('mouseMoved', 915, 192, 1);
    await mouse('mouseReleased', 915, 192, 0, 'left');
    await waitFor('1 received · sample.svg');
    await drop(folder, 915);
    await waitFor('2 received');
    await drop(files[0], 495);
    await waitFor('1 selected');
    await drop(rejected, 495);
    await waitFor('Choose an image or PDF');
    await drop(oversized, 495);
    await waitFor('File exceeds 5 MiB');

    await page.send('Page.setInterceptFileChooserDialog', { enabled: true });
    let picker;
    page.on('Page.fileChooserOpened', ({ backendNodeId }) => {
        picker = page.send('DOM.setFileInputFiles', { backendNodeId, files });
    });
    await click(495, 190);
    await waitFor('3 selected');
    await picker;
    await page.eval(`(() => {
        const dt = new DataTransfer();
        for (const name of ['first.png', 'second.png'])
            dt.items.add(new File(['sample'], name, { type: 'image/png' }));
        document.querySelector('textarea').dispatchEvent(new ClipboardEvent('paste',
            { clipboardData: dt, bubbles: true, cancelable: true }));
    })()`);
    await waitFor('2 selected');
    await drop([...files, extra], 495);
    await waitFor('Select up to 3 files');
} finally {
    page?.close();
    browser?.close();
    server.close();
    rmSync(scratch, { recursive: true, force: true });
}
