package com.awaui.rider.preview

import com.awaui.rider.hotreload.AwAuiHotReloadService
import com.awaui.rider.lang.AwAuiFileType
import com.google.gson.JsonObject
import com.intellij.openapi.application.ApplicationManager
import com.intellij.openapi.components.service
import com.intellij.openapi.editor.event.DocumentEvent
import com.intellij.openapi.editor.event.DocumentListener
import com.intellij.openapi.fileEditor.*
import com.intellij.openapi.fileEditor.impl.text.TextEditorProvider
import com.intellij.openapi.project.DumbAware
import com.intellij.openapi.project.Project
import com.intellij.openapi.util.UserDataHolderBase
import com.intellij.openapi.vfs.LocalFileSystem
import com.intellij.openapi.vfs.VfsUtilCore
import com.intellij.openapi.vfs.VirtualFile
import java.awt.*
import java.awt.event.*
import java.awt.image.BufferedImage
import java.beans.PropertyChangeListener
import java.io.ByteArrayInputStream
import java.io.File
import java.nio.file.Path
import java.util.Base64
import java.util.UUID
import java.util.concurrent.Executors
import java.util.concurrent.ScheduledFuture
import java.util.concurrent.TimeUnit
import javax.imageio.ImageIO
import javax.swing.*

/**
 * Native Split Editor (`Code | Split | Preview`) for `.awaui` files and pure C# (`.cs`) files
 * decorated with `[AwAuiPreview]` in JetBrains Rider, backed by the exact same `AwAUI.PreviewWorker`
 * headless pure-C# SIMD renderer.
 */
class AwAuiSplitEditorProvider : FileEditorProvider, DumbAware {
    companion object {
        private const val MAX_CSHARP_SCAN_BYTES = 512L * 1024L
        private val PREVIEW_ATTR_REGEX = Regex("""\[\s*(?:[\w.:]+\.)?AwAuiPreview(?:Attribute)?\b""")

        fun isAwAuiFile(file: VirtualFile): Boolean =
            file.fileType == AwAuiFileType.INSTANCE || file.extension.equals("awaui", ignoreCase = true)

        fun isPreviewableCSharpFile(file: VirtualFile): Boolean {
            if (!file.extension.equals("cs", ignoreCase = true) || file.isDirectory || !file.isValid) {
                return false
            }
            if (file.length > MAX_CSHARP_SCAN_BYTES) {
                return false
            }
            val text = runCatching {
                FileDocumentManager.getInstance().getCachedDocument(file)?.text
                    ?: VfsUtilCore.loadText(file)
            }.getOrNull() ?: return false
            return text.contains("AwAuiPreview") && PREVIEW_ATTR_REGEX.containsMatchIn(text)
        }
    }

    override fun accept(project: Project, file: VirtualFile): Boolean =
        isAwAuiFile(file) || isPreviewableCSharpFile(file)

    override fun createEditor(project: Project, file: VirtualFile): FileEditor {
        val textEditor = TextEditorProvider.getInstance().createEditor(project, file) as TextEditor
        val previewEditor = AwAuiPreviewFileEditor(project, file)
        val initialLayout = if (isAwAuiFile(file)) {
            TextEditorWithPreview.Layout.SHOW_EDITOR_AND_PREVIEW
        } else {
            // For pure C# [AwAuiPreview] files, open in Code mode by default with Code | Split | Preview switcher in the toolbar.
            TextEditorWithPreview.Layout.SHOW_EDITOR
        }
        return TextEditorWithPreview(
            textEditor,
            previewEditor,
            "AwAUI Editor",
            initialLayout
        )
    }

    override fun getEditorTypeId(): String = "awaui-split-editor"
    override fun getPolicy(): FileEditorPolicy = FileEditorPolicy.HIDE_DEFAULT_EDITOR
}

class AwAuiPreviewFileEditor(
    private val project: Project,
    private val file: VirtualFile
) : UserDataHolderBase(), FileEditor {
    private val scheduler = Executors.newSingleThreadScheduledExecutor { r ->
        Thread(r, "AwAUI-Rider-PreviewDebounce").apply { isDaemon = true }
    }
    private val sessionId: String = "rider-${UUID.randomUUID()}"
    private val fileUri: String = Path.of(file.path).toUri().toASCIIString()

    private val rootPanel = JPanel(BorderLayout())
    private val variantBox = JComboBox<String>()
    private val variantIds = mutableListOf<String>()
    private val statusLabel = JLabel("AwAUI Preview: Loading...")
    private val errorLabel = JLabel().apply {
        isVisible = false
        foreground = Color.WHITE
        background = Color(185, 28, 28)
        isOpaque = true
        border = BorderFactory.createEmptyBorder(6, 10, 6, 10)
    }

    @Volatile private var currentImage: BufferedImage? = null
    @Volatile private var scale: Double = 1.0
    @Volatile private var dark = false
    @Volatile private var rtl = false
    @Volatile private var safeMode = false
    @Volatile private var inspectMode = false
    @Volatile private var inspectRect: Rectangle? = null
    @Volatile private var lastSourcePath: String? = null
    @Volatile private var lastSourceLine: Int? = null
    @Volatile private var lastSourceColumn: Int? = null
    @Volatile private var moveInFlight = false
    @Volatile private var activeVariantId: String? = null
    private var pendingLiveUpdate: ScheduledFuture<*>? = null
    private var suppressVariantEvent = false

    private val documentListener = object : DocumentListener {
        override fun documentChanged(event: DocumentEvent) {
            pendingLiveUpdate?.cancel(false)
            val text = event.document.text
            pendingLiveUpdate = scheduler.schedule({
                project.service<AwAuiHotReloadService>().requestPreviewAsync(
                    "awaui/preview/update",
                    mapOf("uri" to fileUri, "text" to text, "sessionId" to sessionId)
                ) { reply ->
                    moveInFlight = false
                    if (reply != null) handleReply(reply)
                }
            }, 150, TimeUnit.MILLISECONDS)
        }
    }

    private val canvasPanel = object : JPanel() {
        init {
            isFocusable = true
            focusTraversalKeysEnabled = false
            background = Color(30, 32, 36)
            addMouseMotionListener(object : MouseMotionAdapter() {
                override fun mouseMoved(e: MouseEvent) {
                    if (moveInFlight) return
                    moveInFlight = true
                    if (inspectMode) {
                        sendCommand(mapOf("cmd" to "inspect", "x" to e.x, "y" to e.y))
                    } else {
                        sendCommand(mapOf("cmd" to "pointer", "kind" to "move", "x" to e.x, "y" to e.y, "button" to -1, "buttons" to 0))
                    }
                }

                override fun mouseDragged(e: MouseEvent) {
                    if (inspectMode || moveInFlight) return
                    moveInFlight = true
                    sendCommand(mapOf("cmd" to "pointer", "kind" to "move", "x" to e.x, "y" to e.y, "button" to -1, "buttons" to 1))
                }
            })
            addMouseListener(object : MouseAdapter() {
                override fun mousePressed(e: MouseEvent) {
                    requestFocusInWindow()
                    val sourcePath = lastSourcePath
                    if (inspectMode && sourcePath != null) {
                        jumpToSource(sourcePath, lastSourceLine, lastSourceColumn)
                        return
                    }
                    sendCommand(mapOf("cmd" to "pointer", "kind" to "down", "x" to e.x, "y" to e.y, "button" to (e.button - 1), "buttons" to 1))
                }

                override fun mouseReleased(e: MouseEvent) {
                    if (inspectMode) return
                    sendCommand(mapOf("cmd" to "pointer", "kind" to "up", "x" to e.x, "y" to e.y, "button" to (e.button - 1), "buttons" to 0))
                }

                override fun mouseExited(e: MouseEvent) {
                    moveInFlight = false
                    if (inspectMode) {
                        inspectRect = null
                        lastSourcePath = null
                        lastSourceLine = null
                        lastSourceColumn = null
                        repaint()
                    } else {
                        sendCommand(mapOf("cmd" to "pointer", "kind" to "leave", "x" to e.x, "y" to e.y, "button" to -1, "buttons" to 0))
                    }
                }
            })
            addMouseWheelListener { e ->
                sendCommand(mapOf("cmd" to "wheel", "x" to e.x, "y" to e.y, "deltaY" to e.preciseWheelRotation * 120.0, "deltaX" to 0.0))
            }
            addKeyListener(object : KeyAdapter() {
                override fun keyPressed(e: KeyEvent) {
                    val key = mapSwingKey(e) ?: return
                    if (e.keyCode == KeyEvent.VK_TAB) e.consume()
                    sendCommand(
                        mapOf(
                            "cmd" to "key",
                            "kind" to "down",
                            "key" to key,
                            "shift" to e.isShiftDown,
                            "ctrl" to e.isControlDown,
                            "alt" to e.isAltDown,
                            "meta" to e.isMetaDown
                        )
                    )
                }

                override fun keyReleased(e: KeyEvent) {
                    val key = mapSwingKey(e) ?: return
                    sendCommand(
                        mapOf(
                            "cmd" to "key",
                            "kind" to "up",
                            "key" to key,
                            "shift" to e.isShiftDown,
                            "ctrl" to e.isControlDown,
                            "alt" to e.isAltDown,
                            "meta" to e.isMetaDown
                        )
                    )
                }

                override fun keyTyped(e: KeyEvent) {
                    if (e.keyChar != KeyEvent.CHAR_UNDEFINED && !e.keyChar.isISOControl() &&
                        !e.isControlDown && !e.isMetaDown && !e.isAltDown
                    ) {
                        sendCommand(mapOf("cmd" to "text", "text" to e.keyChar.toString()))
                    }
                }
            })
        }

        override fun paintComponent(g: Graphics) {
            super.paintComponent(g)
            val img = currentImage ?: return
            val g2 = g as Graphics2D
            val currentScale = scale.coerceAtLeast(0.5)
            val logicalW = (img.width / currentScale).toInt().coerceAtLeast(1)
            val logicalH = (img.height / currentScale).toInt().coerceAtLeast(1)
            g2.setRenderingHint(RenderingHints.KEY_INTERPOLATION, RenderingHints.VALUE_INTERPOLATION_BILINEAR)
            g2.drawImage(img, 0, 0, logicalW, logicalH, null)
            val rect = inspectRect
            if (inspectMode && rect != null) {
                g2.color = Color(56, 189, 248, 45)
                g2.fill(rect)
                g2.color = Color(56, 189, 248)
                g2.stroke = BasicStroke(2f)
                g2.draw(rect)
            }
        }
    }

    init {
        variantBox.addActionListener {
            if (suppressVariantEvent) return@addActionListener
            val idx = variantBox.selectedIndex
            if (idx in variantIds.indices) {
                val selectedId = variantIds[idx]
                activeVariantId = selectedId
                mountCurrentComponent(selectedId)
            }
        }

        val toolbar = JPanel(FlowLayout(FlowLayout.LEFT, 6, 4)).apply {
            val sizeBox = JComboBox(arrayOf("640x420", "375x812", "768x1024", "1280x800"))
            sizeBox.addActionListener {
                val parts = (sizeBox.selectedItem as String).split("x")
                sendCommand(mapOf("cmd" to "env", "width" to parts[0].toInt(), "height" to parts[1].toInt()))
            }
            val dprBox = JComboBox(arrayOf("1x", "2x")).apply {
                toolTipText = "Device Pixel Ratio"
                addActionListener {
                    val selectedScale = if (selectedItem == "2x") 2.0 else 1.0
                    sendCommand(mapOf("cmd" to "env", "scale" to selectedScale))
                }
            }
            val darkBtn = JToggleButton("Dark").apply {
                addActionListener {
                    dark = isSelected
                    sendCommand(mapOf("cmd" to "env", "dark" to dark))
                }
            }
            val rtlBtn = JToggleButton("RTL").apply {
                addActionListener {
                    rtl = isSelected
                    sendCommand(mapOf("cmd" to "env", "rtl" to rtl))
                }
            }
            val safeBtn = JToggleButton("Safe").apply {
                toolTipText = "Disable project code (standalone safe preview)"
                addActionListener {
                    safeMode = isSelected
                    mountCurrentComponent(activeVariantId)
                }
            }
            val inspectBtn = JToggleButton("Inspect").apply {
                addActionListener {
                    inspectMode = isSelected
                    if (!inspectMode) {
                        inspectRect = null
                        lastSourcePath = null
                        canvasPanel.repaint()
                    }
                }
            }
            val reloadBtn = JButton("Reload").apply {
                addActionListener { mountCurrentComponent(activeVariantId) }
            }
            add(variantBox)
            add(sizeBox)
            add(dprBox)
            add(darkBtn)
            add(rtlBtn)
            add(safeBtn)
            add(inspectBtn)
            add(reloadBtn)
            add(statusLabel)
        }

        val topPanel = JPanel(BorderLayout()).apply {
            add(toolbar, BorderLayout.NORTH)
            add(errorLabel, BorderLayout.SOUTH)
        }

        rootPanel.add(topPanel, BorderLayout.NORTH)
        rootPanel.add(JScrollPane(canvasPanel), BorderLayout.CENTER)

        // Hook live-as-you-type preview updates via DocumentListener!
        FileDocumentManager.getInstance().getDocument(file)?.addDocumentListener(documentListener, this)
        mountCurrentComponent(null)
    }

    private fun mapSwingKey(e: KeyEvent): String? = when (e.keyCode) {
        KeyEvent.VK_ENTER -> "Enter"
        KeyEvent.VK_BACK_SPACE -> "Backspace"
        KeyEvent.VK_TAB -> "Tab"
        KeyEvent.VK_ESCAPE -> "Escape"
        KeyEvent.VK_DELETE -> "Delete"
        KeyEvent.VK_HOME -> "Home"
        KeyEvent.VK_END -> "End"
        KeyEvent.VK_LEFT -> "ArrowLeft"
        KeyEvent.VK_RIGHT -> "ArrowRight"
        KeyEvent.VK_UP -> "ArrowUp"
        KeyEvent.VK_DOWN -> "ArrowDown"
        KeyEvent.VK_SPACE -> " "
        KeyEvent.VK_SHIFT -> "Shift"
        KeyEvent.VK_CONTROL -> "Control"
        KeyEvent.VK_ALT -> "Alt"
        KeyEvent.VK_META -> "Meta"
        in KeyEvent.VK_A..KeyEvent.VK_Z -> ('a' + (e.keyCode - KeyEvent.VK_A)).toString()
        in KeyEvent.VK_0..KeyEvent.VK_9 -> ('0' + (e.keyCode - KeyEvent.VK_0)).toString()
        else -> e.keyChar.takeIf { it != KeyEvent.CHAR_UNDEFINED && !it.isISOControl() }?.toString()
    }

    private fun mountCurrentComponent(variantId: String?) {
        val docText = FileDocumentManager.getInstance().getDocument(file)?.text
        val params = linkedMapOf<String, Any?>(
            "uri" to fileUri,
            "sessionId" to sessionId,
            "disableProjectCode" to safeMode
        )
        if (variantId != null) params["variantId"] = variantId
        if (docText != null) params["text"] = docText
        project.service<AwAuiHotReloadService>().requestPreviewAsync("awaui/preview/open", params) { reply ->
            moveInFlight = false
            if (reply != null) handleReply(reply)
        }
    }

    private fun sendCommand(payload: Map<String, Any?>) {
        val params = LinkedHashMap<String, Any?>(payload.size + 1)
        params.putAll(payload)
        params["sessionId"] = sessionId
        try {
            project.service<AwAuiHotReloadService>().requestPreviewAsync("awaui/preview/command", params) { reply ->
                try {
                    if (reply != null) handleReply(reply)
                } finally {
                    moveInFlight = false
                }
            }
        } catch (_: Exception) {
            moveInFlight = false
        }
    }

    private fun handleReply(obj: JsonObject) {
        moveInFlight = false
        val type = obj.get("type")?.takeIf { !it.isJsonNull && it.isJsonPrimitive }?.asString ?: return
        if (type == "error" || type == "compileError") {
            val errMsg = obj.get("error")?.takeIf { !it.isJsonNull }?.asString ?: "Unknown preview error"
            showError(errMsg)
            return
        }
        if (type == "inspectResult") {
            val info = obj.get("info")?.takeIf { it.isJsonObject }?.asJsonObject
            if (info != null && info.get("Found")?.takeIf { it.isJsonPrimitive }?.asBoolean == true) {
                val x = info.get("X")?.takeIf { it.isJsonPrimitive }?.asInt ?: 0
                val y = info.get("Y")?.takeIf { it.isJsonPrimitive }?.asInt ?: 0
                val w = info.get("Width")?.takeIf { it.isJsonPrimitive }?.asInt ?: 0
                val h = info.get("Height")?.takeIf { it.isJsonPrimitive }?.asInt ?: 0
                inspectRect = Rectangle(x, y, w, h)
                lastSourcePath = info.get("SourcePath")?.takeIf { !it.isJsonNull }?.asString
                lastSourceLine = info.get("SourceLine")?.takeIf { !it.isJsonNull && it.isJsonPrimitive }?.asInt
                lastSourceColumn = info.get("SourceColumn")?.takeIf { !it.isJsonNull && it.isJsonPrimitive }?.asInt
                val tag = info.get("Tag")?.takeIf { !it.isJsonNull }?.asString ?: ""
                val componentName = info.get("ComponentName")?.takeIf { !it.isJsonNull }?.asString ?: ""
                val lineSuffix = lastSourceLine?.let { ":${it + 1}" } ?: ""
                SwingUtilities.invokeLater {
                    statusLabel.text = if (componentName.isNotEmpty()) "<$tag> $componentName$lineSuffix" else "<$tag>$lineSuffix"
                    canvasPanel.repaint()
                }
            } else {
                inspectRect = null
                lastSourcePath = null
                lastSourceLine = null
                lastSourceColumn = null
                SwingUtilities.invokeLater {
                    canvasPanel.repaint()
                }
            }
            return
        }
        if (type == "frame") {
            val err = obj.get("error")?.takeIf { !it.isJsonNull }?.asString
            val pngB64 = obj.get("pngBase64")?.takeIf { !it.isJsonNull }?.asString
            val img = pngB64?.let {
                ImageIO.read(ByteArrayInputStream(Base64.getDecoder().decode(it)))
            }
            val w = obj.get("width")?.takeIf { it.isJsonPrimitive }?.asInt ?: 0
            val h = obj.get("height")?.takeIf { it.isJsonPrimitive }?.asInt ?: 0
            val frameScale = obj.get("scale")?.takeIf { !it.isJsonNull && it.isJsonPrimitive }?.asDouble?.takeIf { it > 0.0 } ?: 1.0
            val ms = obj.get("frameMs")?.takeIf { it.isJsonPrimitive }?.asLong ?: 0L
            val variants = obj.get("variants")?.takeIf { it.isJsonArray }?.asJsonArray
            SwingUtilities.invokeLater {
                errorLabel.isVisible = !err.isNullOrEmpty()
                if (!err.isNullOrEmpty()) errorLabel.text = err
                if (variants != null && variants.size() > 0) {
                    suppressVariantEvent = true
                    try {
                        variantBox.removeAllItems()
                        variantIds.clear()
                        for (el in variants) {
                            if (!el.isJsonObject) continue
                            val vo = el.asJsonObject
                            val id = vo.get("Id")?.takeIf { !it.isJsonNull }?.asString ?: continue
                            val name = vo.get("Name")?.takeIf { !it.isJsonNull }?.asString ?: id
                            val vw = vo.get("Width")?.takeIf { it.isJsonPrimitive }?.asInt ?: 0
                            val vh = vo.get("Height")?.takeIf { it.isJsonPrimitive }?.asInt ?: 0
                            variantIds.add(id)
                            variantBox.addItem("$name (${vw}×${vh})")
                        }
                        val matchIdx = activeVariantId?.let { variantIds.indexOf(it) } ?: -1
                        if (matchIdx in variantIds.indices) {
                            variantBox.selectedIndex = matchIdx
                        } else if (variantIds.isNotEmpty()) {
                            variantBox.selectedIndex = 0
                            activeVariantId = variantIds[0]
                        }
                    } finally {
                        suppressVariantEvent = false
                    }
                }
                scale = frameScale
                if (img != null) {
                    currentImage = img
                    val logicalW = (img.width / frameScale).toInt().coerceAtLeast(1)
                    val logicalH = (img.height / frameScale).toInt().coerceAtLeast(1)
                    canvasPanel.preferredSize = Dimension(logicalW, logicalH)
                    canvasPanel.revalidate()
                    canvasPanel.repaint()
                }
                statusLabel.text = "${w}×${h} · ${ms}ms"
            }
        }
    }

    private fun jumpToSource(sourcePath: String, sourceLine: Int? = null, sourceColumn: Int? = null) {
        ApplicationManager.getApplication().executeOnPooledThread {
            val resolved = resolveSourceFile(sourcePath) ?: return@executeOnPooledThread
            val vf = LocalFileSystem.getInstance().findFileByNioFile(resolved.toPath()) ?: return@executeOnPooledThread
            ApplicationManager.getApplication().invokeLater {
                if (!project.isDisposed) {
                    val descriptor = if (sourceLine != null) {
                        OpenFileDescriptor(project, vf, sourceLine.coerceAtLeast(0), (sourceColumn ?: 0).coerceAtLeast(0))
                    } else {
                        OpenFileDescriptor(project, vf)
                    }
                    descriptor.navigate(true)
                }
            }
        }
    }

    private fun resolveSourceFile(sourcePath: String): File? {
        val direct = File(sourcePath)
        if (direct.isAbsolute) return direct.takeIf { it.isFile }

        val baseFile = project.basePath?.let { p ->
            runCatching { File(p).canonicalFile }.getOrElse { File(p).absoluteFile }
        }
        var dir: File? = File(file.path).parentFile?.let { d ->
            runCatching { d.canonicalFile }.getOrElse { d.absoluteFile }
        }
        while (dir != null) {
            val candidate = File(dir, sourcePath)
            if (candidate.isFile) return candidate
            if (baseFile != null && dir == baseFile) break
            dir = dir.parentFile
        }

        if (baseFile != null) {
            val fromBase = File(baseFile, sourcePath)
            if (fromBase.isFile) return fromBase
        }
        return null
    }

    private fun showError(msg: String) {
        val singleLine = msg.replace(Regex("\\s+"), " ").trim()
        SwingUtilities.invokeLater {
            errorLabel.text = singleLine
            errorLabel.toolTipText = msg
            errorLabel.isVisible = true
        }
    }

    override fun getComponent(): JComponent = rootPanel
    override fun getPreferredFocusedComponent(): JComponent = canvasPanel
    override fun getName(): String = "Preview"
    override fun setState(state: FileEditorState) {}
    override fun isModified(): Boolean = false
    override fun isValid(): Boolean = file.isValid
    override fun addPropertyChangeListener(listener: PropertyChangeListener) {}
    override fun removePropertyChangeListener(listener: PropertyChangeListener) {}
    override fun getFile(): VirtualFile = file

    override fun dispose() {
        pendingLiveUpdate?.cancel(true)
        scheduler.shutdownNow()
        if (!project.isDisposed) {
            try {
                project.service<AwAuiHotReloadService>().requestPreviewAsync(
                    "awaui/preview/close",
                    mapOf("sessionId" to sessionId)
                ) {}
            } catch (_: Exception) {
            }
        }
    }
}
