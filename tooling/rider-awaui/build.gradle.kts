plugins {
    id("java")
    id("org.jetbrains.kotlin.jvm") version "2.1.20"
    id("org.jetbrains.intellij.platform") version "2.5.0"
}

group = "com.awaui"
version = (findProperty("pluginVersion") as String?)?.takeIf { it.isNotBlank() } ?: "0.2.15"

repositories {
    mavenCentral()
    intellijPlatform {
        defaultRepositories()
    }
}

dependencies {
    intellijPlatform {
        val localRider = (findProperty("riderLocalPath") as String?)?.takeIf { it.isNotBlank() }
        if (localRider != null) {
            local(localRider)
            // Some local Rider distributions omit the debugger API from the product classpath.
            val debuggerApi = fileTree(localRider) { include("Contents/lib/intellij.platform.debugger.jar", "lib/intellij.platform.debugger.jar") }
            project.dependencies.add("compileOnly", debuggerApi)
        } else {
            rider("2026.1.4", useInstaller = false)
        }
        pluginVerifier()
        zipSigner()
    }
}

kotlin {
    jvmToolchain(21)
    compilerOptions {
        freeCompilerArgs.add("-Xskip-metadata-version-check")
    }
}

intellijPlatform {
    buildSearchableOptions = false
    instrumentCode = false
    pluginConfiguration {
        id = "com.awaui.ide"
        name = "AwAUI"
        version = project.version.toString()
        description = """
            Full IDE support for AwAUI (.awaui) single-file components in JetBrains Rider:
            <ul>
                <li>Native syntax highlighting, brace matching, and block commenting</li>
                <li>Roslyn C#, CSS4, and Tailwind v4 IntelliSense via shared awaui-lsp</li>
                <li>Interactive Split-Editor Live Preview powered by AwAUI.PreviewWorker</li>
                <li>Zero-config F5 Debug Hot Reload (style patches &amp; collectible ALC component patches)</li>
            </ul>
        """.trimIndent()
        vendor {
            name = "AwAUI"
            url = "https://awaui.com"
        }
        changeNotes = """
            <h3>0.2.4</h3>
            <ul>
                <li>Full multi-language syntax highlighting for embedded C# (@code, @(), @if, @onclick), CSS4 (&lt;style&gt; &amp; inline style="..."), Tailwind v4 variants, and Component vs Intrinsic tags (27 customizable Color Scheme entries)</li>
                <li>Automatic Explorer &amp; Solution View file nesting (.awaui.cs, .awaui.css, .awaui.global.css under .awaui)</li>
                <li>Auto-Fit Zoom (Fit, 25%-200%, Ctrl/Cmd + Wheel), multi-tab sessionId isolation, and ordered interactive click forwarding in Split Live Preview</li>
                <li>Multi-target &lt;TargetFrameworks&gt; project evaluation, automatic ShadcnTheme / Application.Initialize() preview setup, and Roslyn @bind State&lt;T&gt; + AwAUI.Controls tag resolution parity</li>
                <li>Open-ended IDE compatibility (sinceBuild 251+, compatible with Rider 2025.1 through 2026.2+)</li>
            </ul>
            <h3>0.2.3</h3>
            <ul>
                <li>Fixed preview <code>JsonNull</code> crashes on non-mount frames and inspect misses</li>
                <li>Added per-tab preview session isolation (<code>sessionId</code>), URI percent-encoding, and variant selection persistence</li>
                <li>Added HiDPI DPR (1x/2x) rendering, Safe Mode preview toggle, full keyboard/drag/leave input forwarding, and off-EDT inspect click-to-source</li>
                <li>Fixed <code>awaui-lsp</code> stderr pipe deadlock, process cleanup, JSON-RPC error/shutdown handling, and added Debug -&gt; Copy AwAUI Hot Reload Environment Variables</li>
                <li>Fixed <code>@{ ... }</code> code-block lexing, plain-text <code>else</code> highlighting, interpolated strings inside double-quoted attributes, and case-insensitive <code>&lt;/style&gt;</code> closing tags</li>
            </ul>
            <h3>0.2.0</h3>
            <ul>
                <li>Initial release with native .awaui syntax highlighting, brace matching, and commenting</li>
                <li>Bundled Roslyn C#, CSS4, Tailwind v4, and AwAUI Markup LSP 3.17 language server</li>
                <li>Interactive Split Editor Live Preview (Code | Split | Preview) with live-as-you-type hot updates and [AwAuiPreview] variants</li>
                <li>Zero-config F5 Debug Hot Reload for .awaui components and .css stylesheets with state preservation</li>
            </ul>
        """.trimIndent()
        ideaVersion {
            sinceBuild = "261.26222"
            untilBuild = provider { null }
        }
    }
}

val stageAwAuiServer = tasks.register<Copy>("stageAwAuiServer") {
    description = "Copies published awaui-lsp, awaui-preview, and AwAUI.HotReload.Agent binaries into plugin resources."
    val repoRoot = projectDir.parentFile.parentFile
    val explicitDir = (findProperty("awauiServerDir") as String?)?.takeIf { it.isNotBlank() }?.let { File(it) }
    val defaultPublishedDir = File(repoRoot, "artifacts/ide-server")

    when {
        explicitDir != null -> {
            from(explicitDir)
        }
        defaultPublishedDir.isDirectory -> {
            from(defaultPublishedDir)
        }
        else -> {
            // Local development fallback when building without pre-staged dotnet publish output
            from(File(repoRoot, "src/tools/AwAUI.LanguageServer/bin/Release/net10.0"))
            from(File(repoRoot, "src/tools/AwAUI.PreviewWorker/bin/Release/net10.0"))
            from(File(repoRoot, "src/tools/AwAUI.HotReload.Agent/bin/Release/net10.0")) {
                include("AwAUI.HotReload.Agent.dll")
            }
            exclude("*.pdb")
        }
    }

    into(layout.buildDirectory.dir("awaui-server"))
    duplicatesStrategy = DuplicatesStrategy.EXCLUDE
}

tasks {
    prepareSandbox {
        dependsOn(stageAwAuiServer)
        from(layout.buildDirectory.dir("awaui-server")) {
            into("${intellijPlatform.projectName.get()}/server")
        }
    }
}
