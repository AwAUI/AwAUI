import { createAwAuiRuntime } from './_content/AwAUI.Browser/awaui-boot.js';

const runtime = await createAwAuiRuntime();
const config = runtime.getConfig();
await runtime.runMain(config.mainAssemblyName, []);
