// 页面脚本：创建 .NET WebAssembly 运行时并运行 Main。
// 不用 dotnet.run()：它在 Main 返回后会退出运行时，而这里 Main 只做初始化，之后由浏览器事件驱动。
import { createAwAuiRuntime } from './_content/AwAUI.Browser/awaui-boot.js';

const runtime = await createAwAuiRuntime();
const config = runtime.getConfig();
await runtime.runMain(config.mainAssemblyName, []);
