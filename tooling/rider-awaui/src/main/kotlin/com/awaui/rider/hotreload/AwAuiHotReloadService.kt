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
import com.intellij.openapi.application.ApplicationManager
import com.intellij.openapi.components.Service
import com.intellij.openapi.components.service
import com.intellij.openapi.editor.Document
import com.intellij.openapi.fileEditor.FileDocumentManager
import com.intellij.openapi.fileEditor.FileDocumentManagerListener
import com.intellij.openapi.ide.CopyPasteManager
import com.intellij.openapi.project.DumbAware
import com.intellij.openapi.project.Project
import com.intellij.openapi.startup.ProjectActivity
import com.intellij.openapi.vfs.VirtualFile
import com.intellij.xdebugger.XDebugProcess
import com.intellij.xdebugger.XDebuggerManager
import com.intellij.xdebugger.XDebuggerManagerListener
import java.awt.datatransfer.StringSelection
import java.io.*
import java.nio.charset.StandardCharsets
import java.nio.file.Path
import java.util.concurrent.Callable
import java.util.concurrent.Executors
import java.util.concurrent.Future
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicInteger

/**
 * Project-level F5 Debug Hot Reload coordinator client for JetBrains Rider.
 * Launches the shared `awaui-lsp` daemon's `awaui/hotReload` coordinator, exposes the
 * environment variables (`AWAUI_HOTRELOAD_ENDPOINT`, `DOTNET_STARTUP_HOOKS`,
 * `DOTNET_MODIFIABLE_ASSEMBLIES=debug`, `AWAUI_HOTRELOAD=1`) for Rider debug run configurations,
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

    @Volatile private var disposed = false
    @Volatile private var proc: Process? = null
    private var outStream: OutputStream? = null
    private var inStream: BufferedInputStream? = null
    @Volatile private var processInitialized = false
    @Volatile private var endpointUrl: String? = null
    @Volatile private var startupHookPath: String? = null
    private val stderrLock = Any()
    private val stderrLines = ArrayDeque<String>()
    @Volatile private var stderrThread: Thread? = null

    fun onDebugStarted() {
        activeDebugSessions.incrementAndGet()
        ensureStartedAsync()
    }

    fun onDebugStopped() {
        val prev = activeDebugSessions.getAndUpdate { maxOf(0, it - 1) }
        if (prev > 0 && activeDebugSessions.get() == 0 && !disposed && !executor.isShutdown) {
            try {
                executor.submit { stopHotReloadSync() }
            } catch (_: Exception) {
            }
        }
    }

    fun isDebugging(): Boolean = activeDebugSessions.get() > 0

    fun getDebugEnvironmentVariables(): Map<String, String> {
        val env = linkedMapOf(
            "DOTNET_MODIFIABLE_ASSEMBLIES" to "debug",
            "AWAUI_HOTRELOAD" to "1"
        )
        endpointUrl?.let { env["AWAUI_HOTRELOAD_ENDPOINT"] = it }
        val hook = startupHookPath ?: AwAuiServerLocator.resolveStartupHookDll(project)?.absolutePath
        hook?.let { env["DOTNET_STARTUP_HOOKS"] = it }
        return env
    }

    fun ensureStartedAsync() {
        if (disposed || executor.isShutdown) return
        try {
            executor.submit {
                try {
                    ensureStartedSync()
                } catch (_: Exception) {
                }
            }
        } catch (_: Exception) {
        }
    }

    fun copyHotReloadEnvToClipboardAsync() {
        if (disposed || executor.isShutdown) return
        try {
            executor.submit {
                try {
                    ensureStartedSync()
                    val env = getDebugEnvironmentVariables()
                    val formatted = env.entries.joinToString(";") { (k, v) -> "$k=$v" }
                    ApplicationManager.getApplication().invokeLater {
                        CopyPasteManager.getInstance().setContents(StringSelection(formatted))
                    }
                    val endpoint = env["AWAUI_HOTRELOAD_ENDPOINT"] ?: "ready"
                    notify(
                        "Copied AwAUI Hot Reload environment variables ($endpoint). Paste into your Rider Run Configuration's Environment variables field.",
                        NotificationType.INFORMATION
                    )
                } catch (ex: Exception) {
                    notify("Failed to start AwAUI Hot Reload coordinator: ${ex.message}", NotificationType.WARNING)
                }
            }
        } catch (_: Exception) {
        }
    }

    /** Submits a JSON-RPC request to the shared `awaui-lsp` daemon on its serialized executor. */
    fun submitRpc(method: String, params: Map<String, Any?>): Future<JsonObject?>? {
        if (disposed || executor.isShutdown) return null
        return try {
            executor.submit(Callable<JsonObject?> {
                ensureProcessStartedSync()
                sendRequestSync(method, params)
            })
        } catch (_: Exception) {
            null
        }
    }

    /** Shared preview RPC bridge via the same `awaui-lsp` daemon (supports live unsaved-buffer HotPatchCompiler!). */
    fun requestPreviewAsync(method: String, params: Map<String, Any?>, onResult: (JsonObject?) -> Unit) {
        if (disposed || executor.isShutdown) {
            onResult(null)
            return
        }
        try {
            executor.submit {
                try {
                    ensureProcessStartedSync()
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
        } catch (_: Exception) {
            onResult(null)
        }
    }

    fun applyFileAsync(file: VirtualFile, text: String? = null) {
        if (disposed || executor.isShutdown) return
        if (!file.name.endsWith(".awaui", ignoreCase = true) && !file.name.endsWith(".css", ignoreCase = true)) {
            return
        }
        val uri = Path.of(file.path).toUri().toASCIIString()
        try {
            executor.submit {
                try {
                    ensureStartedSync()
                    val res = sendRequestSync(
                        "awaui/hotReload/applyFile",
                        mapOf(
                            "uri" to uri,
                            "text" to text
                        )
                    ) ?: return@submit

                    val ok = res.get("ok")?.takeIf { it.isJsonPrimitive }?.asBoolean == true
                    val channel = res.get("channel")?.takeIf { !it.isJsonNull }?.asString ?: "patch"
                    val ms = res.get("elapsedMs")?.takeIf { it.isJsonPrimitive }?.asLong ?: 0L
                    val clients = res.get("clientsNotified")?.takeIf { it.isJsonPrimitive }?.asInt ?: 0
                    if (ok) {
                        if (clients > 0) {
                            notify("AwAUI Hot Reload: ${file.name} ($channel, ${ms}ms)", NotificationType.INFORMATION)
                        }
                    } else {
                        val err = res.get("error")?.takeIf { !it.isJsonNull }?.asString ?: "Hot reload patch failed."
                        notify("AwAUI Hot Reload (${file.name}): $err", NotificationType.WARNING)
                    }
                } catch (ex: Exception) {
                    notify("AwAUI Hot Reload error: ${ex.message}", NotificationType.WARNING)
                }
            }
        } catch (_: Exception) {
        }
    }

    @Synchronized
    private fun ensureProcessStartedSync() {
        if (proc?.isAlive == true && processInitialized) return
        cleanupProcessLocked()

        val cmd = AwAuiServerLocator.resolveLspCommand(project).apply {
            project.basePath?.let { withWorkingDirectory(Path.of(it)) }
        }
        synchronized(stderrLock) { stderrLines.clear() }
        val p = cmd.createProcess()
        stderrThread = startStderrDrainThread(p)
        proc = p
        outStream = p.outputStream
        inStream = BufferedInputStream(p.inputStream)

        try {
            sendRequestSync(
                "initialize",
                mapOf(
                    "processId" to ProcessHandle.current().pid(),
                    "rootPath" to project.basePath
                )
            )
            sendNotificationSync("initialized", emptyMap<String, Any>())
            processInitialized = true
        } catch (ex: Exception) {
            cleanupProcessLocked()
            throw ex
        }
    }

    @Synchronized
    private fun ensureStartedSync() {
        ensureProcessStartedSync()
        if (endpointUrl != null) return

        try {
            val hr = sendRequestSync("awaui/hotReload/start", emptyMap<String, Any>())
            val ep = hr?.get("endpoint")?.takeIf { !it.isJsonNull && it.isJsonPrimitive }?.asString
            if (ep.isNullOrBlank()) {
                throw IllegalStateException("awaui-lsp did not return a hot reload endpoint.")
            }
            endpointUrl = ep
            startupHookPath = hr.get("startupHookPath")?.takeIf { !it.isJsonNull && it.isJsonPrimitive }?.asString
                ?: AwAuiServerLocator.resolveStartupHookDll(project)?.absolutePath
        } catch (ex: Exception) {
            if (proc?.isAlive != true) {
                cleanupProcessLocked()
            }
            throw ex
        }
    }

    @Synchronized
    private fun stopHotReloadSync() {
        if (proc?.isAlive != true || endpointUrl == null) {
            endpointUrl = null
            return
        }
        try {
            sendRequestSync("awaui/hotReload/stop", emptyMap<String, Any>())
        } catch (_: Exception) {
        } finally {
            endpointUrl = null
        }
    }

    private fun startStderrDrainThread(process: Process): Thread {
        val t = Thread({
            try {
                BufferedReader(InputStreamReader(process.errorStream, StandardCharsets.UTF_8)).use { reader ->
                    while (true) {
                        val line = reader.readLine() ?: break
                        val trimmed = line.trim()
                        if (trimmed.isNotEmpty()) {
                            synchronized(stderrLock) {
                                if (stderrLines.size >= 24) stderrLines.removeFirst()
                                stderrLines.addLast(trimmed)
                            }
                        }
                    }
                }
            } catch (_: Exception) {
            }
        }, "AwAUI-Rider-LspStderr").apply {
            isDaemon = true
            start()
        }
        return t
    }

    private fun buildStreamClosedMessage(method: String): String {
        val p = proc
        if (p != null) {
            try { p.waitFor(250, TimeUnit.MILLISECONDS) } catch (_: Exception) {}
        }
        try { stderrThread?.join(250) } catch (_: Exception) {}

        val exitSuffix = if (p != null && !p.isAlive) " (exit code ${p.exitValue()})" else ""
        val stderrSnippet = synchronized(stderrLock) {
            stderrLines.joinToString(" | ").take(600)
        }
        return if (stderrSnippet.isNotEmpty()) {
            "awaui-lsp stream closed while waiting for '$method'$exitSuffix: $stderrSnippet"
        } else {
            "awaui-lsp stream closed while waiting for '$method'$exitSuffix. Ensure .NET 10 or .NET 11 runtime is installed."
        }
    }

    @Synchronized
    private fun sendRequestSync(method: String, params: Any): JsonObject? {
        val id = nextId.getAndIncrement()
        val body = gson.toJson(mapOf("jsonrpc" to "2.0", "id" to id, "method" to method, "params" to params))
        try {
            writeFrame(body)
            while (true) {
                val msg = readFrame() ?: throw IOException(buildStreamClosedMessage(method))
                val msgId = msg.get("id")?.takeIf { it.isJsonPrimitive && it.asJsonPrimitive.isNumber }?.asInt
                if (msgId == id) {
                    if (msg.has("error") && !msg.get("error").isJsonNull) {
                        val errEl = msg.get("error")
                        val errMsg = if (errEl.isJsonObject) {
                            errEl.asJsonObject.get("message")?.takeIf { !it.isJsonNull }?.asString ?: errEl.toString()
                        } else {
                            errEl.toString()
                        }
                        throw IllegalStateException("LSP error for '$method': $errMsg")
                    }
                    return msg.get("result")?.takeIf { it.isJsonObject }?.asJsonObject
                }
            }
        } catch (ex: IOException) {
            cleanupProcessLocked()
            throw ex
        }
    }

    @Synchronized
    private fun sendNotificationSync(method: String, params: Any) {
        try {
            writeFrame(gson.toJson(mapOf("jsonrpc" to "2.0", "method" to method, "params" to params)))
        } catch (ex: IOException) {
            cleanupProcessLocked()
            throw ex
        }
    }

    private fun writeFrame(json: String) {
        val out = outStream ?: throw IOException("awaui-lsp output stream is not available.")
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
        if (buf.size < contentLength) return null
        val parsed = JsonParser.parseString(String(buf, StandardCharsets.UTF_8))
        return parsed.takeIf { it.isJsonObject }?.asJsonObject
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

    private fun closeStreamsLocked() {
        try { outStream?.close() } catch (_: Exception) {}
        try { inStream?.close() } catch (_: Exception) {}
        outStream = null
        inStream = null
    }

    private fun cleanupProcessLocked() {
        val p = proc
        closeStreamsLocked()
        forceTerminateProcess(p)
        proc = null
        processInitialized = false
        endpointUrl = null
    }

    private fun forceTerminateProcess(p: Process?) {
        if (p == null) return
        try {
            p.toHandle().descendants().forEach { child ->
                try { child.destroyForcibly() } catch (_: Exception) {}
            }
        } catch (_: Exception) {
        }
        try { p.destroyForcibly() } catch (_: Exception) {}
    }

    @Synchronized
    private fun gracefulShutdownSync() {
        val p = proc ?: return
        if (!p.isAlive) {
            cleanupProcessLocked()
            return
        }
        try {
            if (endpointUrl != null) {
                try { sendRequestSync("awaui/hotReload/stop", emptyMap<String, Any>()) } catch (_: Exception) {}
                endpointUrl = null
            }
            try { sendRequestSync("shutdown", emptyMap<String, Any>()) } catch (_: Exception) {}
            try { sendNotificationSync("exit", emptyMap<String, Any>()) } catch (_: Exception) {}
            p.waitFor(1, TimeUnit.SECONDS)
        } catch (_: Exception) {
        } finally {
            cleanupProcessLocked()
        }
    }

    private fun notify(message: String, type: NotificationType) {
        if (project.isDisposed) return
        NotificationGroupManager.getInstance()
            .getNotificationGroup("AwAUI.HotReload")
            ?.createNotification(message, type)
            ?.notify(project)
    }

    override fun dispose() {
        disposed = true
        try {
            if (!executor.isShutdown) {
                val future = executor.submit { gracefulShutdownSync() }
                future.get(2, TimeUnit.SECONDS)
            }
        } catch (_: Exception) {
        } finally {
            executor.shutdownNow()
            forceTerminateProcess(proc)
            synchronized(this) {
                cleanupProcessLocked()
            }
        }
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

class AwAuiApplyHotReloadAction : AnAction(), DumbAware {
    override fun actionPerformed(e: AnActionEvent) {
        val project = e.project ?: return
        val vf = e.getData(CommonDataKeys.VIRTUAL_FILE) ?: return
        val doc = FileDocumentManager.getInstance().getDocument(vf)
        project.service<AwAuiHotReloadService>().applyFileAsync(vf, doc?.text)
    }
}

class AwAuiCopyHotReloadEnvAction : AnAction(), DumbAware {
    override fun actionPerformed(e: AnActionEvent) {
        val project = e.project ?: return
        project.service<AwAuiHotReloadService>().copyHotReloadEnvToClipboardAsync()
    }
}
