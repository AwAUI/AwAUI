package com.awaui.rider.hotreload

import com.awaui.rider.lsp.AwAuiServerLocator
import com.google.gson.Gson
import com.google.gson.JsonObject
import com.google.gson.JsonParser
import com.intellij.notification.NotificationGroupManager
import com.intellij.notification.NotificationType
import com.intellij.openapi.Disposable
import com.intellij.openapi.actionSystem.AnAction
import com.intellij.openapi.actionSystem.AnActionEvent
import com.intellij.openapi.actionSystem.CommonDataKeys
import com.intellij.openapi.components.Service
import com.intellij.openapi.components.service
import com.intellij.openapi.editor.Document
import com.intellij.openapi.fileEditor.FileDocumentManager
import com.intellij.openapi.fileEditor.FileDocumentManagerListener
import com.intellij.openapi.project.Project
import com.intellij.openapi.startup.ProjectActivity
import com.intellij.openapi.vfs.VirtualFile
import com.intellij.xdebugger.XDebugProcess
import com.intellij.xdebugger.XDebuggerManager
import com.intellij.xdebugger.XDebuggerManagerListener
import java.io.*
import java.nio.charset.StandardCharsets
import java.util.concurrent.Executors
import java.util.concurrent.atomic.AtomicInteger

/**
 * Project-level F5 Debug Hot Reload coordinator client for JetBrains Rider.
 * Launches the shared `awaui-lsp` daemon's `awaui/hotReload/*` coordinator, exposes the
 * environment variables (`AWAUI_HOTRELOAD_ENDPOINT`, `DOTNET_STARTUP_HOOKS`,
 * `DOTNET_MODIFIABLE_ASSEMBLIES=debug`, `AwAUI_HOTRELOAD=1`) for Rider debug run configurations,
 * and pushes Style / Collectible-ALC Component patches automatically whenever `.awaui` or `.css`
 * files are saved during an active Rider debug session.
 */
@Service(Service.Level.PROJECT)
class AwAuiHotReloadService(private val project: Project) : Disposable {
    private val gson = Gson()
    private val executor = Executors.newSingleThreadExecutor { r ->
        Thread(r, "AwAUI-Rider-HotReload").apply { isDaemon = true }
    }
    private val nextId = AtomicInteger(1)
    private val activeDebugSessions = AtomicInteger(0)

    private var proc: Process? = null
    private var outStream: OutputStream? = null
    private var inStream: BufferedInputStream? = null
    @Volatile private var endpointUrl: String? = null
    @Volatile private var startupHookPath: String? = null

    fun onDebugStarted() {
        activeDebugSessions.incrementAndGet()
        ensureStartedAsync()
    }

    fun onDebugStopped() {
        activeDebugSessions.updateAndGet { maxOf(0, it - 1) }
    }

    fun isDebugging(): Boolean = activeDebugSessions.get() > 0

    fun getDebugEnvironmentVariables(): Map<String, String> {
        val env = linkedMapOf(
            "DOTNET_MODIFIABLE_ASSEMBLIES" to "debug",
            "AwAUI_HOTRELOAD" to "1"
        )
        endpointUrl?.let { env["AWAUI_HOTRELOAD_ENDPOINT"] = it }
        val hook = startupHookPath ?: AwAuiServerLocator.resolveStartupHookDll(project)?.absolutePath
        hook?.let { env["DOTNET_STARTUP_HOOKS"] = it }
        return env
    }

    fun ensureStartedAsync() {
        executor.submit { ensureStartedSync() }
    }

    /** Shared preview RPC bridge via the same `awaui-lsp` daemon (supports live unsaved-buffer HotPatchCompiler!). */
    fun requestPreviewAsync(method: String, params: Map<String, Any?>, onResult: (JsonObject?) -> Unit) {
        executor.submit {
            try {
                ensureStartedSync()
                val res = sendRequestSync(method, params)
                onResult(res)
            } catch (ex: Exception) {
                val err = JsonObject().apply {
                    addProperty("type", "error")
                    addProperty("error", ex.message ?: "Preview RPC failed")
                }
                onResult(err)
            }
        }
    }

    fun applyFileAsync(file: VirtualFile, text: String? = null) {
        if (!file.name.endsWith(".awaui", ignoreCase = true) && !file.name.endsWith(".css", ignoreCase = true)) {
            return
        }
        executor.submit {
            try {
                ensureStartedSync()
                val res = sendRequestSync("awaui/hotReload/applyFile", mapOf(
                    "uri" to file.url.replace("file://", "file:///").replace("file:////", "file:///"),
                    "text" to text
                )) ?: return@submit

                val ok = res.get("ok")?.asBoolean == true
                val channel = res.get("channel")?.asString ?: "patch"
                val ms = res.get("elapsedMs")?.asLong ?: 0L
                val clients = res.get("clientsNotified")?.asInt ?: 0
                if (ok) {
                    if (clients > 0) {
                        notify("AwAUI Hot Reload: ${file.name} ($channel, ${ms}ms)", NotificationType.INFORMATION)
                    }
                } else {
                    val err = res.get("error")?.asString ?: "Hot reload patch failed."
                    notify("AwAUI Hot Reload (${file.name}): $err", NotificationType.WARNING)
                }
            } catch (ex: Exception) {
                notify("AwAUI Hot Reload error: ${ex.message}", NotificationType.WARNING)
            }
        }
    }

    @Synchronized
    private fun ensureStartedSync() {
        if (proc?.isAlive == true && endpointUrl != null) return
        val cmd = AwAuiServerLocator.resolveLspCommand(project).apply {
            project.basePath?.let { withWorkDirectory(it) }
        }
        val p = cmd.createProcess()
        proc = p
        outStream = p.outputStream
        inStream = BufferedInputStream(p.inputStream)

        sendRequestSync("initialize", mapOf(
            "processId" to ProcessHandle.current().pid(),
            "rootPath" to project.basePath
        ))
        sendNotificationSync("initialized", emptyMap<String, Any>())

        val hr = sendRequestSync("awaui/hotReload/start", emptyMap<String, Any>())
        endpointUrl = hr?.get("endpoint")?.asString
        startupHookPath = hr?.get("startupHookPath")?.takeIf { !it.isJsonNull }?.asString
            ?: AwAuiServerLocator.resolveStartupHookDll(project)?.absolutePath
    }

    @Synchronized
    private fun sendRequestSync(method: String, params: Any): JsonObject? {
        val id = nextId.getAndIncrement()
        val body = gson.toJson(mapOf("jsonrpc" to "2.0", "id" to id, "method" to method, "params" to params))
        writeFrame(body)
        while (true) {
            val msg = readFrame() ?: return null
            if (msg.has("id") && msg.get("id").asInt == id) {
                return msg.getAsJsonObject("result")
            }
        }
    }

    @Synchronized
    private fun sendNotificationSync(method: String, params: Any) {
        writeFrame(gson.toJson(mapOf("jsonrpc" to "2.0", "method" to method, "params" to params)))
    }

    private fun writeFrame(json: String) {
        val out = outStream ?: return
        val bytes = json.toByteArray(StandardCharsets.UTF_8)
        val header = "Content-Length: ${bytes.size}\r\n\r\n".toByteArray(StandardCharsets.US_ASCII)
        out.write(header)
        out.write(bytes)
        out.flush()
    }

    private fun readFrame(): JsonObject? {
        val input = inStream ?: return null
        var contentLength = -1
        while (true) {
            val line = readHeaderLine(input) ?: return null
            if (line.isEmpty()) break
            if (line.startsWith("Content-Length:", ignoreCase = true)) {
                contentLength = line.substringAfter(':').trim().toIntOrNull() ?: -1
            }
        }
        if (contentLength <= 0) return null
        val buf = input.readNBytes(contentLength)
        return JsonParser.parseString(String(buf, StandardCharsets.UTF_8)).asJsonObject
    }

    private fun readHeaderLine(input: InputStream): String? {
        val sb = StringBuilder()
        while (true) {
            val b = input.read()
            if (b < 0) return null
            if (b == '\n'.code) break
            if (b != '\r'.code) sb.append(b.toChar())
        }
        return sb.toString()
    }

    private fun notify(message: String, type: NotificationType) {
        NotificationGroupManager.getInstance()
            .getNotificationGroup("AwAUI.HotReload")
            .createNotification(message, type)
            .notify(project)
    }

    override fun dispose() {
        executor.shutdownNow()
        try { proc?.destroyForcibly() } catch (_: Exception) {}
    }
}

class AwAuiDebugHotReloadStartupActivity : ProjectActivity {
    override suspend fun execute(project: Project) {
        val service = project.service<AwAuiHotReloadService>()
        val connection = project.messageBus.connect(service)

        connection.subscribe(XDebuggerManager.TOPIC, object : XDebuggerManagerListener {
            override fun processStarted(debugProcess: XDebugProcess) = service.onDebugStarted()
            override fun processStopped(debugProcess: XDebugProcess) = service.onDebugStopped()
        })

        connection.subscribe(FileDocumentManagerListener.TOPIC, object : FileDocumentManagerListener {
            override fun beforeDocumentSaving(document: Document) {
                if (!service.isDebugging()) return
                val vf = FileDocumentManager.getInstance().getFile(document) ?: return
                service.applyFileAsync(vf, document.text)
            }
        })
    }
}

class AwAuiApplyHotReloadAction : AnAction() {
    override fun actionPerformed(e: AnActionEvent) {
        val project = e.project ?: return
        val vf = e.getData(CommonDataKeys.VIRTUAL_FILE) ?: return
        val doc = FileDocumentManager.getInstance().getDocument(vf)
        project.service<AwAuiHotReloadService>().applyFileAsync(vf, doc?.text)
    }
}
