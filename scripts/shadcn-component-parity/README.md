# shadcn 组件一致性校验

把 shadcn/ui 官方 `new-york-v4`（Radix 版）的组件源码和 AwAUI 的 `src/AwAUI.Shadcn`
做静态比对，产出一份人读报告，并可以当回归门禁用（出现新差异时 exit 1）。

纯 `node`（>= 18）运行，无 npm 依赖，不构建、不开浏览器。

## 准备官方源码

需要一个 shadcn/ui 的 checkout，默认读 `D:\ui`，可用环境变量改成任意目录：

```powershell
$env:SHADCN_UI_DIR = "E:\src\ui"
```

只读以下几个位置，不需要装依赖、不需要 build：

| 路径（相对 `<SHADCN_UI_DIR>`） | 用途 |
| --- | --- |
| `apps/v4/registry/new-york-v4/ui/*.tsx` | 官方组件源码 |
| `apps/v4/registry/new-york-v4/examples/*.tsx` | 官方示例，用于数测试覆盖 |
| `apps/v4/content/docs/**/meta.json` | 官方文档导航树 |
| `apps/v4/lib/config.ts` | 官方顶部导航 |
| `apps/v4/app/globals.css` | 官方主题 token |

比对结果跟 commit 强相关，`paths.mjs` 里的 `EXPECTED_OFFICIAL_COMMIT` 钉住了基准版本：

```
7d685c2bd1f478c9227ccf762c5724d98d15bbcd
```

官方工作区不是这个 commit 时，`--check` 直接判失败，避免拿错版本得出的差异当回归。

## 用法

在本目录下执行：

```powershell
node extract.mjs                     # 两侧源码 -> extract.json
node compare.mjs                     # extract.json -> PARITY-REPORT.md + report.json
node compare.mjs --check             # 与 known-diffs.json 比对，出现新差异则 exit 1
node compare.mjs --write-baseline    # 把当前差异冻结成新的基线
```

`extract.mjs` 可接 `--out <路径>` 指定中间产物位置，默认写在本目录的 `extract.json`。

### 产物

| 文件 | 是否入库 | 说明 |
| --- | --- | --- |
| `paths.mjs` | 是 | 路径与基准 commit 的唯一来源 |
| `extract.mjs` | 是 | 抽取源码里的类名与变体 |
| `compare.mjs` | 是 | 做 diff、出报告、做基线校验 |
| `known-diffs.json` | 是 | 已接受的差异基线，`--check` 的唯一依据 |
| `PARITY-REPORT.md` | 是（脚本生成） | 人读报告，贴 issue 用 |
| `extract.json` | 否（脚本生成） | 中间模型 |
| `report.json` | 否（脚本生成） | 机器结果，仅调试用 |

后两个中间产物已在 `.gitignore` 里忽略，不需要提交。

## 基线怎么用

`known-diffs.json` 里每条 key 对应一条可行动的差异，例如：

```
slot:accordion-content      data-slot 的类名差异
cva-base:toggleVariants     CVA 基础类差异
nav-page-missing:xxx        Gallery 缺的组件页
demo-missing:typography     缺示例的组件
theme-light:--surface       主题 token 缺失
```

- 修好了某项：跑 `--check` 会报 `goneDiffs`，确认后 `--write-baseline` 重新冻结。
- 引入了新差异：`--check` 报 `newDiffs` 并 exit 1。
- 不要手改 `known-diffs.json`，它由脚本确定性生成。

## 换官方版本时

1. 更新官方 checkout 到目标 commit。
2. 改 `paths.mjs` 的 `EXPECTED_OFFICIAL_COMMIT`。
3. `node extract.mjs && node compare.mjs`，人工看一遍新报告。
4. 确认新差异都是可接受的，再 `node compare.mjs --write-baseline`。

## 检测盲区

这是**源码字符串**比对，不是渲染断言。下面这些情况它看不到或会误判，报告第 8 节有同样说明：

1. 不跑渲染：CSS 优先级、实际布局、`tailwind-merge` 冲突合并、CSS 变量最终值、`@theme` 映射都没求值。
2. 跨文件 `X.Y` 成员表达式解析不到（如 `ToggleStyles.Base + ToggleStyles.Size(Size)`），相关 `data-slot` 拿不到类串，可能漏判。
3. 空类槽位静默跳过：427 个 `data-slot` 只有 291 个抽到类，其余既不比也不报“未知”。
4. 动画类在忽略白名单里（`animate-in` / `fade-in-0` / `zoom-in-95` 等），本库用 `animate-aw-*` 等价实现，所以动画本身不被检查。
5. 只覆盖 `new-york-v4` / Radix 一套，官方 `base` / `aria` / blocks / charts 未比。
6. CVA 只比 token 集合，不比顺序与冲突语义；手写分支靠 `HANDWRITTEN` 表 5 条人工映射，新增手写组件不会被自动识别。
7. 导航只比一级标签与页面 id，不比路由嵌套、页面章节、重定向，也不校验外链地址。
8. 演示覆盖只数数量（`Demo<` / `LinkDemo(`），不比 demo 代码是否与官方示例等价。
