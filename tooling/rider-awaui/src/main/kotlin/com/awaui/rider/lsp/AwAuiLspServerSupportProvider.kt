package com.awaui.rider.lsp

import com.awaui.rider.lang.AwAuiFileType
import com.intellij.execution.configurations.GeneralCommandLine
import com.intellij.ide.plugins.PluginManagerCore
import com.intellij.openapi.extensions.PluginId
import com.intellij.openapi.project.Project
import com.intellij.openapi.vfs.VirtualFile
import com.intellij.platform.lsp.api.LspServerSupportProvider
import com.intellij.platform.lsp.api.ProjectWideLspServerDescriptor
import java.io.File

/**
 * Resolves the bundled or workspace-built AwAUI tooling binaries (`awaui-lsp`, `awaui-preview`,
 * and `AwAUI.HotReload.Agent.dll`) shared identically with VS Code.
 */
object AwAuiServerLocator {
    private val pluginServerDir: File?
        get() = PluginManagerCore.getPlugin(PluginId.getId("com.awaui.rider"))
            ?.pluginPath?.toFile()?.let { File(it, "server") }

    fun resolveLspCommand(project: Project): GeneralCommandLine {
        val candidates = buildList {
            pluginServerDir?.let {
                add(File(it, "awaui-lsp.dll"))
                add(File(it, "awaui-lsp"))
            }
            project.basePath?.let { root ->
                add(File(root, "src/tools/AwAUI.LanguageServer/bin/Debug/net11.0/awaui-lsp.dll"))
                add(File(root, "src/tools/AwAUI.LanguageServer/bin/Release/net11.0/awaui-lsp.dll"))
            }
        }

        for (file in candidates) {
            if (file.isFile) {
                return if (file.name.endsWith(".dll")) {
                    GeneralCommandLine("dotnet", file.absolutePath)
                } else {
                    GeneralCommandLine(file.absolutePath)
                }
            }
        }
        return GeneralCommandLine("awaui-lsp")
    }

    fun resolvePreviewWorkerCommand(project: Project): GeneralCommandLine? {
        val candidates = buildList {
            pluginServerDir?.let { add(File(it, "awaui-preview.dll")) }
            project.basePath?.let { root ->
                add(File(root, "src/tools/AwAUI.PreviewWorker/bin/Debug/net11.0/awaui-preview.dll"))
                add(File(root, "src/tools/AwAUI.PreviewWorker/bin/Release/net11.0/awaui-preview.dll"))
            }
        }
        val found = candidates.firstOrNull { it.isFile } ?: return null
        return GeneralCommandLine("dotnet", found.absolutePath)
    }

    fun resolveStartupHookDll(project: Project): File? {
        val candidates = buildList {
            pluginServerDir?.let { add(File(it, "AwAUI.HotReload.Agent.dll")) }
            project.basePath?.let { root ->
                add(File(root, "src/tools/AwAUI.HotReload.Agent/bin/Debug/net11.0/AwAUI.HotReload.Agent.dll"))
                add(File(root, "src/tools/AwAUI.HotReload.Agent/bin/Release/net11.0/AwAUI.HotReload.Agent.dll"))
            }
        }
        return candidates.firstOrNull { it.isFile }
    }
}

/**
 * Connects JetBrains Rider's native IntelliJ Platform LSP client to the shared `awaui-lsp` server
 * for full Roslyn C#, CSS4, Tailwind v4, and AwAUI Markup IntelliSense, Diagnostics, Hover,
 * Go-to-Definition, Rename, Formatting, Semantic Tokens, and Document Colors.
 */
class AwAuiLspServerSupportProvider : LspServerSupportProvider {
    override fun fileOpened(
        project: Project,
        file: VirtualFile,
        serverStarter: LspServerSupportProvider.LspServerStarter
    ) {
        if (file.fileType == AwAuiFileType.INSTANCE || file.extension.equals("awaui", ignoreCase = true)) {
            serverStarter.ensureServerStarted(AwAuiLspServerDescriptor(project))
        }
    }
}

class AwAuiLspServerDescriptor(project: Project) : ProjectWideLspServerDescriptor(project, "AwAUI") {
    override fun isSupportedFile(file: VirtualFile): Boolean =
        file.fileType == AwAuiFileType.INSTANCE || file.extension.equals("awaui", ignoreCase = true)

    override fun createCommandLine(): GeneralCommandLine =
        AwAuiServerLocator.resolveLspCommand(project).apply {
            project.basePath?.let { withWorkDirectory(it) }
        }
}
