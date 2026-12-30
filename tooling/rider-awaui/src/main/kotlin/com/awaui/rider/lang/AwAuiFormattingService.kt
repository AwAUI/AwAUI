package com.awaui.rider.lang

import com.awaui.rider.hotreload.AwAuiHotReloadService
import com.google.gson.JsonObject
import com.intellij.formatting.FormattingContext
import com.intellij.formatting.service.AsyncDocumentFormattingService
import com.intellij.formatting.service.AsyncFormattingRequest
import com.intellij.formatting.service.FormattingService
import com.intellij.openapi.components.service
import com.intellij.openapi.editor.Document
import com.intellij.psi.PsiFile
import java.nio.file.Path
import java.util.concurrent.CancellationException
import java.util.concurrent.Future
import java.util.concurrent.TimeUnit

/**
 * Native JetBrains Rider formatting service for `.awaui` files.
 * Integrates directly with `Ctrl+Alt+L` (Reformat Code), `Code -> Reformat Code`,
 * right-click context menu `Reformat Code`, and Actions on Save by delegating to
 * AwAUI's shared `MarkupFormatter` via `awaui-lsp` (`awaui/formatDocument`).
 */
class AwAuiFormattingService : AsyncDocumentFormattingService() {
    override fun getFeatures(): Set<FormattingService.Feature> = emptySet()

    override fun canFormat(file: PsiFile): Boolean =
        file.fileType == AwAuiFileType.INSTANCE ||
            file.virtualFile?.extension.equals("awaui", ignoreCase = true)

    override fun getNotificationGroupId(): String = "AwAUI.Formatting"

    override fun getName(): String = "AwAUI"

    /**
     * Avoid force-saving unsaved editor buffers to disk before formatting because we pass
     * `formattingRequest.documentText` directly to `awaui-lsp`.
     */
    override fun prepareForFormatting(document: Document, formattingContext: FormattingContext) {
        // Intentionally no-op: formatting operates on the in-memory document text.
    }

    override fun createFormattingTask(formattingRequest: AsyncFormattingRequest): FormattingTask? {
        val context = formattingRequest.context
        val project = context.project
        if (project.isDisposed) return null

        val psiFile = context.containingFile
        val indentOptions = context.codeStyleSettings.getIndentOptionsByFile(psiFile)
        val tabSize = indentOptions.INDENT_SIZE.takeIf { it > 0 } ?: 4
        val insertSpaces = !indentOptions.USE_TAB_CHARACTER
        val fileUri = context.virtualFile?.let { vf ->
            runCatching { Path.of(vf.path).toUri().toASCIIString() }.getOrNull()
        } ?: "file:///${psiFile.name}"

        return object : FormattingTask {
            @Volatile
            private var cancelled = false

            @Volatile
            private var pendingCall: Future<JsonObject?>? = null

            override fun run() {
                if (cancelled || project.isDisposed) return

                val sourceText = formattingRequest.documentText
                val future = project.service<AwAuiHotReloadService>().submitRpc(
                    "awaui/formatDocument",
                    mapOf(
                        "uri" to fileUri,
                        "text" to sourceText,
                        "tabSize" to tabSize,
                        "insertSpaces" to insertSpaces
                    )
                )
                if (future == null) {
                    formattingRequest.onError(
                        "AwAUI Reformat Code",
                        "AwAUI language service is unavailable."
                    )
                    return
                }

                pendingCall = future
                try {
                    val reply = future.get(20, TimeUnit.SECONDS)
                    if (cancelled) return
                    if (reply == null) {
                        formattingRequest.onError(
                            "AwAUI Reformat Code",
                            "AwAUI language server returned an empty formatting response."
                        )
                        return
                    }

                    val ok = reply.get("ok")?.takeIf { it.isJsonPrimitive }?.asBoolean == true
                    if (!ok) {
                        val err = reply.get("error")?.takeIf { !it.isJsonNull && it.isJsonPrimitive }?.asString
                            ?: "Cannot format .awaui file because it contains syntax errors."
                        formattingRequest.onError("AwAUI Reformat Code", err)
                        return
                    }

                    val changed = reply.get("changed")?.takeIf { it.isJsonPrimitive }?.asBoolean == true
                    val formatted = reply.get("formatted")?.takeIf { !it.isJsonNull && it.isJsonPrimitive }?.asString
                    if (changed && formatted != null) {
                        formattingRequest.onTextReady(formatted)
                    } else {
                        formattingRequest.onTextReady(null)
                    }
                } catch (_: CancellationException) {
                    // Request was cancelled by Rider (e.g., user triggered another format or closed editor).
                } catch (_: InterruptedException) {
                    Thread.currentThread().interrupt()
                } catch (ex: Exception) {
                    if (!cancelled) {
                        val msg = ex.cause?.message ?: ex.message ?: "AwAUI formatting failed."
                        formattingRequest.onError("AwAUI Reformat Code", msg)
                    }
                }
            }

            override fun cancel(): Boolean {
                cancelled = true
                pendingCall?.cancel(true)
                return true
            }

            override fun isRunUnderProgress(): Boolean = true
        }
    }
}
