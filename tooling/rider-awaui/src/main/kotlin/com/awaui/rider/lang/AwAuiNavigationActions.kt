package com.awaui.rider.lang

import com.awaui.rider.hotreload.AwAuiHotReloadService
import com.intellij.notification.NotificationGroupManager
import com.intellij.notification.NotificationType
import com.intellij.openapi.actionSystem.ActionUpdateThread
import com.intellij.openapi.actionSystem.AnAction
import com.intellij.openapi.actionSystem.AnActionEvent
import com.intellij.openapi.actionSystem.CommonDataKeys
import com.intellij.openapi.application.ApplicationManager
import com.intellij.openapi.components.service
import com.intellij.openapi.fileEditor.FileDocumentManager
import com.intellij.openapi.fileEditor.OpenFileDescriptor
import com.intellij.openapi.project.DumbAware
import com.intellij.openapi.project.Project
import com.intellij.openapi.vfs.LocalFileSystem
import com.intellij.openapi.vfs.VirtualFile
import com.intellij.xdebugger.XDebuggerManager
import java.io.File
import java.net.URI
import java.nio.file.Path
import java.util.concurrent.TimeUnit

internal object AwAuiNavigationSupport {
    fun isAwAuiMarkup(file: VirtualFile): Boolean =
        file.fileType == AwAuiFileType.INSTANCE || file.extension.equals("awaui", ignoreCase = true)

    fun isAwAuiCodeBehind(file: VirtualFile): Boolean {
        if (!file.name.endsWith(".awaui.cs", ignoreCase = true)) return false
        val siblingMarkup = File(file.path.dropLast(3))
        return siblingMarkup.isFile
    }

    fun isAwAuiGenerated(file: VirtualFile): Boolean {
        if (file.name.endsWith(".awaui.g.cs", ignoreCase = true)) return true
        if (!file.name.endsWith(".g.cs", ignoreCase = true)) return false
        val doc = FileDocumentManager.getInstance().getCachedDocument(file)
        val head = doc?.text?.take(4096) ?: return false
        return head.contains(".awaui\"", ignoreCase = true) ||
            (head.contains("ComponentSource(") && head.contains(".awaui", ignoreCase = true))
    }

    fun hasSiblingCodeBehind(file: VirtualFile): Boolean {
        if (!isAwAuiMarkup(file)) return false
        return File(file.path + ".cs").isFile
    }

    fun isSupportedNavigationFile(file: VirtualFile): Boolean =
        isAwAuiMarkup(file) || isAwAuiCodeBehind(file) || isAwAuiGenerated(file)

    fun navigate(e: AnActionEvent, target: String) {
        val project = e.project ?: return
        val file = e.getData(CommonDataKeys.VIRTUAL_FILE) ?: return
        if (!isSupportedNavigationFile(file)) return

        val editor = e.getData(CommonDataKeys.EDITOR)
        val logicalPos = editor?.caretModel?.logicalPosition
        val line = logicalPos?.line ?: 0
        val column = logicalPos?.column ?: 0
        val text = editor?.document?.text ?: FileDocumentManager.getInstance().getCachedDocument(file)?.text
        val fileUri = runCatching { Path.of(file.path).toUri().toASCIIString() }.getOrNull() ?: return

        val params = linkedMapOf<String, Any?>(
            "uri" to fileUri,
            "position" to mapOf("line" to line, "character" to column),
            "target" to target
        )
        if (text != null) {
            params["text"] = text
        }

        ApplicationManager.getApplication().executeOnPooledThread {
            if (project.isDisposed) return@executeOnPooledThread
            val future = project.service<AwAuiHotReloadService>().submitRpc("awaui/navigate/toggleView", params)
            val reply = runCatching { future?.get(15, TimeUnit.SECONDS) }.getOrNull()
            if (reply == null) {
                notify(project, "AwAUI language server did not respond to navigation request.", NotificationType.WARNING)
                return@executeOnPooledThread
            }

            val found = reply.get("found")?.takeIf { it.isJsonPrimitive }?.asBoolean == true
            val targetUri = reply.get("uri")?.takeIf { !it.isJsonNull && it.isJsonPrimitive }?.asString
            if (!found || targetUri.isNullOrBlank()) {
                val reason = reply.get("reason")?.takeIf { !it.isJsonNull && it.isJsonPrimitive }?.asString
                if (!reason.isNullOrBlank()) {
                    notify(project, reason, NotificationType.INFORMATION)
                }
                return@executeOnPooledThread
            }

            val rangeObj = reply.get("range")?.takeIf { it.isJsonObject }?.asJsonObject
            val startObj = rangeObj?.get("start")?.takeIf { it.isJsonObject }?.asJsonObject
            val targetLine = startObj?.get("line")?.takeIf { it.isJsonPrimitive }?.asInt ?: 0
            val targetCol = startObj?.get("character")?.takeIf { it.isJsonPrimitive }?.asInt ?: 0

            val targetPath = runCatching { Path.of(URI(targetUri)) }.getOrNull() ?: return@executeOnPooledThread
            val targetVf = LocalFileSystem.getInstance().refreshAndFindFileByNioFile(targetPath)
            if (targetVf == null) {
                notify(project, "Navigation target file not found: $targetPath", NotificationType.WARNING)
                return@executeOnPooledThread
            }
            targetVf.refresh(false, false)

            ApplicationManager.getApplication().invokeLater {
                if (!project.isDisposed) {
                    OpenFileDescriptor(project, targetVf, targetLine.coerceAtLeast(0), targetCol.coerceAtLeast(0))
                        .navigate(true)
                }
            }
        }
    }

    private fun notify(project: Project, message: String, type: NotificationType) {
        if (project.isDisposed) return
        NotificationGroupManager.getInstance()
            .getNotificationGroup("AwAUI.HotReload")
            ?.createNotification(message, type)
            ?.notify(project)
    }
}

/**
 * One-key toggle (`F7`, rebindable) between `.awaui` markup and its generated C# / code-behind view,
 * preserving caret context in both directions. Safely yields to Rider's Step Into when paused at a breakpoint.
 */
class AwAuiToggleCodeViewAction : AnAction(), DumbAware {
    override fun getActionUpdateThread(): ActionUpdateThread = ActionUpdateThread.BGT

    override fun update(e: AnActionEvent) {
        val project = e.project
        val file = e.getData(CommonDataKeys.VIRTUAL_FILE)
        val isDebuggingPaused = project != null &&
            runCatching { XDebuggerManager.getInstance(project).currentSession?.isPaused == true }.getOrDefault(false)
        val supported = project != null && file != null && AwAuiNavigationSupport.isSupportedNavigationFile(file)
        e.presentation.isVisible = supported
        e.presentation.isEnabled = supported && !isDebuggingPaused
    }

    override fun actionPerformed(e: AnActionEvent) {
        AwAuiNavigationSupport.navigate(e, "auto")
    }
}

/** Opens the live generated C# projection (`*.awaui.g.cs`) at the line matching the current `.awaui` caret. */
class AwAuiOpenGeneratedCodeAction : AnAction(), DumbAware {
    override fun getActionUpdateThread(): ActionUpdateThread = ActionUpdateThread.BGT

    override fun update(e: AnActionEvent) {
        val file = e.getData(CommonDataKeys.VIRTUAL_FILE)
        val supported = e.project != null && file != null &&
            (AwAuiNavigationSupport.isAwAuiMarkup(file) || AwAuiNavigationSupport.isAwAuiCodeBehind(file))
        e.presentation.isEnabledAndVisible = supported
    }

    override fun actionPerformed(e: AnActionEvent) {
        AwAuiNavigationSupport.navigate(e, "generated")
    }
}

/** Switches directly to the sibling `.awaui.cs` code-behind file when present. */
class AwAuiOpenCodeBehindAction : AnAction(), DumbAware {
    override fun getActionUpdateThread(): ActionUpdateThread = ActionUpdateThread.BGT

    override fun update(e: AnActionEvent) {
        val file = e.getData(CommonDataKeys.VIRTUAL_FILE)
        val supported = e.project != null && file != null &&
            (AwAuiNavigationSupport.hasSiblingCodeBehind(file) || AwAuiNavigationSupport.isAwAuiGenerated(file))
        e.presentation.isEnabledAndVisible = supported
    }

    override fun actionPerformed(e: AnActionEvent) {
        AwAuiNavigationSupport.navigate(e, "codeBehind")
    }
}
