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
import com.intellij.openapi.vfs.VirtualFile
import java.awt.*
import java.awt.event.*
import java.awt.image.BufferedImage
import java.beans.PropertyChangeListener
import java.io.ByteArrayInputStream
import java.io.File
import java.util.Base64
import java.util.concurrent.Executors
import java.util.concurrent.ScheduledFuture
import java.util.concurrent.TimeUnit
import javax.imageio.ImageIO
import javax.swing.*

/**
 * Native Split Editor (`Code | Split | Preview`) for `.awaui` files in JetBrains Rider,
 * backed by the exact same `AwAUI.PreviewWorker` headless pure-C# SIMD renderer.
 */
class AwAuiSplitEditorProvider : FileEditorProvider, DumbAware {
    override fun accept(project: Project, file: VirtualFile): Boolean =
        file.fileType == AwAuiFileType.INSTANCE || file.extension.equals("awaui", ignoreCase = true)

    override fun createEditor(project: Project, file: VirtualFile): FileEditor {
        val textEditor = TextEditorProvider.getInstance().createEditor(project, file) as TextEditor
        val previewEditor = AwAuiPreviewFileEditor(project, file)
        return TextEditorWithPreview(
            textEditor,
            previewEditor,
            "AwAUI Editor",
            TextEditorWithPreview.Layout.SHOW_EDITOR_AND_PREVIEW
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
    private val fileUri: String = file.url.replace("file://", "file:///").replace("file:////", "file:///")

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
    @Volatile private var dark = false
    @Volatile private var rtl = false
    @Volatile private var inspectMode = false
    @Volatile private var inspectRect: Rectangle? = null
    @Volatile private var lastSourcePath: String? = null
    @Volatile private var moveInFlight = false
    private var pendingLiveUpdate: ScheduledFuture<*>? = null
    private var suppressVariantEvent = false

    private val documentListener = object : DocumentListener {
        override fun documentChanged(event: DocumentEvent) {
            pendingLiveUpdate?.cancel(false)
            val text = event.document.text
            pendingLiveUpdate = scheduler.schedule({
                project.service<AwAuiHotReloadService>().requestPreviewAsync(
                    "awaui/preview/update",
                    mapOf("uri" to fileUri, "text" to text)
                ) { reply -> if (reply != null) handleReply(reply) }
            }, 150, TimeUnit.MILLISECONDS)
        }
    }

    private val canvasPanel = object : JPanel() {
        init {
            isFocusable = true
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
            })
            addMouseListener(object : MouseAdapter() {
                override fun mousePressed(e: MouseEvent) {
                    requestFocusInWindow()
                    if (inspectMode && lastSourcePath != null) {
                        jumpToSource(lastSourcePath!!)
                        return
                    }
                    sendCommand(mapOf("cmd" to "pointer", "kind" to "down", "x" to e.x, "y" to e.y, "button" to (e.button - 1), "buttons" to 1))
                }
                override fun mouseReleased(e: MouseEvent) {
                    if (inspectMode) return
                    sendCommand(mapOf("cmd" to "pointer", "kind" to "up", "x" to e.x, "y" to e.y, "button" to (e.button - 1), "buttons" to 0))
                }
            })
            addMouseWheelListener { e ->
                sendCommand(mapOf("cmd" to "wheel", "x" to e.x, "y" to e.y, "deltaY" to e.preciseWheelRotation * 120.0, "deltaX" to 0.0))
            }
            addKeyListener(object : KeyAdapter() {
                override fun keyTyped(e: KeyEvent) {
                    if (!e.keyChar.isISOControl()) {
                        sendCommand(mapOf("cmd" to "text", "text" to e.keyChar.toString()))
                    }
                }
            })
        }

        override fun paintComponent(g: Graphics) {
            super.paintComponent(g)
            val img = currentImage ?: return
            g.drawImage(img, 0, 0, null)
            val rect = inspectRect
            if (inspectMode && rect != null) {
                val g2 = g as Graphics2D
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
                mountCurrentComponent(variantIds[idx])
            }
        }

        val toolbar = JPanel(FlowLayout(FlowLayout.LEFT, 6, 4)).apply {
            val sizeBox = JComboBox(arrayOf("640x420", "375x812", "768x1024", "1280x800"))
            sizeBox.addActionListener {
                val parts = (sizeBox.selectedItem as String).split("x")
                sendCommand(mapOf("cmd" to "env", "width" to parts[0].toInt(), "height" to parts[1].toInt()))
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
            val inspectBtn = JToggleButton("Inspect").apply {
                addActionListener {
                    inspectMode = isSelected
                    if (!inspectMode) { inspectRect = null; canvasPanel.repaint() }
                }
            }
            val reloadBtn = JButton("Reload").apply {
                addActionListener { mountCurrentComponent(null) }
            }
            add(variantBox)
            add(sizeBox)
            add(darkBtn)
            add(rtlBtn)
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

    private fun mountCurrentComponent(variantId: String?) {
        val params = mutableMapOf<String, Any?>("uri" to fileUri)
        if (variantId != null) params["variantId"] = variantId
        project.service<AwAuiHotReloadService>().requestPreviewAsync("awaui/preview/open", params) { reply ->
            if (reply != null) handleReply(reply)
        }
    }

    private fun sendCommand(payload: Map<String, Any?>) {
        project.service<AwAuiHotReloadService>().requestPreviewAsync("awaui/preview/command", payload) { reply ->
            moveInFlight = false
            if (reply != null) handleReply(reply)
        }
    }

    private fun handleReply(obj: JsonObject) {
        val type = obj.get("type")?.asString ?: return
        if (type == "error" || type == "compileError") {
            showError(obj.get("error")?.asString ?: "Unknown preview error")
            return
        }
        if (type == "inspectResult") {
            val info = obj.getAsJsonObject("info")
            if (info != null && info.get("Found")?.asBoolean == true) {
                inspectRect = Rectangle(
                    info.get("X").asInt,
                    info.get("Y").asInt,
                    info.get("Width").asInt,
                    info.get("Height").asInt
                )
                lastSourcePath = info.get("SourcePath")?.takeIf { !it.isJsonNull }?.asString
                SwingUtilities.invokeLater {
                    statusLabel.text = "<${info.get("Tag").asString}> ${info.get("ComponentName")?.asString ?: ""}"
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
            val w = obj.get("width")?.asInt ?: 0
            val h = obj.get("height")?.asInt ?: 0
            val ms = obj.get("frameMs")?.asLong ?: 0L
            val variants = obj.getAsJsonArray("variants")
            SwingUtilities.invokeLater {
                errorLabel.isVisible = !err.isNullOrEmpty()
                if (!err.isNullOrEmpty()) errorLabel.text = err
                if (variants != null && variants.size() > 0) {
                    suppressVariantEvent = true
                    variantBox.removeAllItems()
                    variantIds.clear()
                    for (el in variants) {
                        val vo = el.asJsonObject
                        variantIds.add(vo.get("Id").asString)
                        variantBox.addItem("${vo.get("Name").asString} (${vo.get("Width").asInt}×${vo.get("Height").asInt})")
                    }
                    suppressVariantEvent = false
                }
                if (img != null) {
                    currentImage = img
                    canvasPanel.preferredSize = Dimension(img.width, img.height)
                    canvasPanel.revalidate()
                    canvasPanel.repaint()
                }
                statusLabel.text = "${w}×${h} · ${ms}ms"
            }
        }
    }

    private fun jumpToSource(sourcePath: String) {
        val base = project.basePath ?: return
        val full = if (File(sourcePath).isAbsolute) File(sourcePath) else File(base, sourcePath)
        val vf = LocalFileSystem.getInstance().findFileByIoFile(full) ?: return
        ApplicationManager.getApplication().invokeLater {
            FileEditorManager.getInstance(project).openFile(vf, true)
        }
    }

    private fun showError(msg: String) {
        SwingUtilities.invokeLater {
            errorLabel.text = msg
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
        project.service<AwAuiHotReloadService>().requestPreviewAsync("awaui/preview/close", emptyMap()) {}
    }
}
