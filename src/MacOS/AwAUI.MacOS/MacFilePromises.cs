using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using AwAUI.Platform;
using static AwAUI.MacOS.Interop.ObjC;

namespace AwAUI.MacOS;

/// <summary>
/// AppKit <c>NSFilePromiseReceiver</c> 互操作层（NativeAOT 友好，裸 ObjC 运行时 + <c>_NSConcreteStackBlock</c> 堆复制块）。
/// 预览阶段只读 <c>fileNames</c> / <c>fileTypes</c> 元数据；放下被接受后在后台 <c>NSOperationQueue</c> 异步兑现到
/// 受限临时目录，绝不阻塞主线程。
/// </summary>
internal static unsafe class MacFilePromises
{
    const int BlockHasCopyDispose = 1 << 25;
    const long NsQualityOfServiceUtility = 17;

    [StructLayout(LayoutKind.Sequential)]
    struct BlockDescriptorWithCopyDispose
    {
        public UIntPtr Reserved;
        public UIntPtr Size;
        public IntPtr Copy;
        public IntPtr Dispose;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct FilePromiseReaderBlock
    {
        public IntPtr Isa;
        public int Flags;
        public int Reserved;
        public IntPtr Invoke;
        public IntPtr Descriptor;
        public IntPtr Context;
    }

    static readonly object s_gate = new();
    static IntPtr s_stackBlockIsa;
    static IntPtr s_blockDescriptor;
    static IntPtr s_operationQueue;
    static bool s_blocksInitialized;
    static IntPtr s_utTypeClass;
    static bool s_utTypeChecked;

    /// <summary>读取 <c>[NSFilePromiseReceiver readableDraggedTypes]</c>；不支持或失败时返回空数组。</summary>
    public static string[] GetReadableDraggedTypes()
    {
        var cls = TryClass("NSFilePromiseReceiver");
        if (cls == IntPtr.Zero) return Array.Empty<string>();
        var sel = Sel("readableDraggedTypes");
        if (SendByte(cls, Sel("respondsToSelector:"), sel) == 0) return Array.Empty<string>();

        var pool = objc_autoreleasePoolPush();
        try
        {
            var array = Send(cls, sel);
            if (array == IntPtr.Zero) return Array.Empty<string>();
            int count = (int)Math.Min(SendULong(array, Sel("count")), 64UL);
            if (count == 0) return Array.Empty<string>();
            var types = new List<string>(count);
            for (int i = 0; i < count; i++)
            {
                var name = GetString(Send(array, Sel("objectAtIndex:"), (long)i), 256);
                if (!string.IsNullOrEmpty(name)) types.Add(name!);
            }
            return types.ToArray();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return Array.Empty<string>();
        }
        finally
        {
            objc_autoreleasePoolPop(pool);
        }
    }

    /// <summary>
    /// 从 pasteboard 读取 file promise：
    /// <paramref name="preview"/> 为 true 时仅构造预览占位 <see cref="VirtualStorageFile"/>，不保留原生 receiver、不读内容；
    /// <paramref name="preview"/> 为 false 时保留 receiver 并返回待启动的 <see cref="MacFilePromiseBatch"/>。
    /// </summary>
    public static IReadOnlyList<VirtualStorageFile> ReadFromPasteboard(
        IntPtr pasteboard,
        int localPathCount,
        bool preview,
        out MacFilePromiseBatch? dropBatch)
    {
        dropBatch = null;
        if (pasteboard == IntPtr.Zero) return Array.Empty<VirtualStorageFile>();

        var receiverClass = TryClass("NSFilePromiseReceiver");
        if (receiverClass == IntPtr.Zero) return Array.Empty<VirtualStorageFile>();

        CountPasteboardItems(pasteboard, out int totalItems, out int fileUrlItems);
        if (!MacFilePromiseMetadata.ShouldReadPromises(localPathCount, totalItems, fileUrlItems))
            return Array.Empty<VirtualStorageFile>();

        var classes = Send(Class("NSArray"), Sel("arrayWithObject:"), receiverClass);
        var options = Send(Class("NSDictionary"), Sel("dictionary"));
        var objects = Send(pasteboard, Sel("readObjectsForClasses:options:"), classes, options);
        if (objects == IntPtr.Zero) return Array.Empty<VirtualStorageFile>();

        int count = (int)Math.Min(SendULong(objects, Sel("count")), (ulong)MacFilePromiseMetadata.MaxTotalPromisedFiles);
        if (count == 0) return Array.Empty<VirtualStorageFile>();

        List<VirtualStorageFile>? previewFiles = preview ? new List<VirtualStorageFile>(count) : null;
        MacFilePromiseBatch? batch = preview ? null : new MacFilePromiseBatch();
        int totalFiles = 0;

        try
        {
            for (int i = 0; i < count && totalFiles < MacFilePromiseMetadata.MaxTotalPromisedFiles; i++)
            {
                var receiver = Send(objects, Sel("objectAtIndex:"), (long)i);
                if (receiver == IntPtr.Zero || SendByte(receiver, Sel("isKindOfClass:"), receiverClass) == 0)
                    continue;

                var fileNames = ReadStringArray(Send(receiver, Sel("fileNames")), MacFilePromiseMetadata.MaxPromisedFilesPerReceiver, MacFilePromiseMetadata.MaxFileNameLength);
                var fileTypes = ReadStringArray(Send(receiver, Sel("fileTypes")), MacFilePromiseMetadata.MaxPromisedFilesPerReceiver, 256);
                var descriptors = MacFilePromiseMetadata.BuildDescriptors(fileNames, fileTypes, ResolveUti);
                if (descriptors.Count == 0) continue;

                totalFiles += descriptors.Count;
                if (preview)
                {
                    foreach (var descriptor in descriptors)
                        previewFiles!.Add(MacFilePromiseBatch.CreatePreviewFile(descriptor));
                }
                else
                {
                    batch!.AddReceiver(descriptors, Retain(receiver));
                }
            }
        }
        catch
        {
            if (batch is not null) AbortDropBatch(batch);
            throw;
        }

        if (preview) return previewFiles!;
        if (batch is null || batch.VirtualFiles.Count == 0) return Array.Empty<VirtualStorageFile>();

        dropBatch = batch;
        return batch.VirtualFiles;
    }

    /// <summary>在 <c>performDragOperation:</c> 确认接受放下后启动后台异步兑现（不阻塞主线程）。</summary>
    public static void StartDropBatch(MacFilePromiseBatch batch)
    {
        ArgumentNullException.ThrowIfNull(batch);
        if (!EnsureRuntimeSupport())
        {
            batch.FailAll(
                new PlatformNotSupportedException("macOS file promise block interop is unavailable on this runtime."),
                ReleaseReceiver);
            return;
        }

        batch.Start(StartSingleReceiver, ReleaseReceiver);
    }

    /// <summary>放下被拒绝或中断时中止批次并释放保留的原生 <c>NSFilePromiseReceiver</c>。</summary>
    public static void AbortDropBatch(MacFilePromiseBatch batch)
    {
        ArgumentNullException.ThrowIfNull(batch);
        batch.Abort(ReleaseReceiver);
    }

    static void StartSingleReceiver(MacFilePromiseReceiverEntry entry, string stagingDir)
    {
        var receiver = entry.NativeReceiver;
        if (receiver == IntPtr.Zero)
        {
            entry.Complete(new IOException("Missing native NSFilePromiseReceiver instance."));
            return;
        }

        var pool = objc_autoreleasePoolPush();
        GCHandle stackHandle = default;
        bool handleAllocated = false;
        try
        {
            var nsDir = NewString(stagingDir);
            var destUrl = Send(Class("NSURL"), Sel("fileURLWithPath:isDirectory:"), nsDir, (byte)1);
            Release(nsDir);
            if (destUrl == IntPtr.Zero)
                throw new IOException("Failed to construct NSURL for file promise staging directory.");

            var emptyOptions = Send(Class("NSDictionary"), Sel("dictionary"));
            stackHandle = GCHandle.Alloc(entry);
            handleAllocated = true;

            var block = new FilePromiseReaderBlock
            {
                Isa = s_stackBlockIsa,
                Flags = BlockHasCopyDispose,
                Reserved = 0,
                Invoke = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, void>)&OnPromiseFileReceived,
                Descriptor = s_blockDescriptor,
                Context = GCHandle.ToIntPtr(stackHandle),
            };

            SendVoid(
                receiver,
                Sel("receivePromisedFilesAtDestination:options:operationQueue:reader:"),
                destUrl,
                emptyOptions,
                s_operationQueue,
                (IntPtr)(&block));
        }
        finally
        {
            if (handleAllocated) stackHandle.Free();
            // 若 AppKit 未把 block 复制到堆上（例如同步完成或直接忽略），由这里负责收尾与释放 receiver。
            if (!entry.WasCopiedToHeap)
            {
                var ptr = entry.TakeNativeReceiver();
                if (ptr != IntPtr.Zero) Release(ptr);
                entry.Complete();
            }
            objc_autoreleasePoolPop(pool);
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    static void OnBlockCopy(IntPtr dstPtr, IntPtr srcPtr)
    {
        try
        {
            var dst = (FilePromiseReaderBlock*)dstPtr;
            var src = (FilePromiseReaderBlock*)srcPtr;
            if (dst == null || src == null) return;
            dst->Context = IntPtr.Zero;
            var srcHandlePtr = src->Context;
            if (srcHandlePtr == IntPtr.Zero) return;
            var entry = GCHandle.FromIntPtr(srcHandlePtr).Target as MacFilePromiseReceiverEntry;
            if (entry is null) return;

            var heapHandle = GCHandle.Alloc(entry);
            dst->Context = GCHandle.ToIntPtr(heapHandle);
            entry.MarkCopiedToHeap();
        }
        catch
        {
            // 禁止托管异常跨过 [UnmanagedCallersOnly] 边界
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    static void OnBlockDispose(IntPtr blockPtr)
    {
        var pool = objc_autoreleasePoolPush();
        try
        {
            var block = (FilePromiseReaderBlock*)blockPtr;
            if (block == null) return;
            var handlePtr = System.Threading.Interlocked.Exchange(ref block->Context, IntPtr.Zero);
            if (handlePtr == IntPtr.Zero) return;

            var handle = GCHandle.FromIntPtr(handlePtr);
            var entry = handle.Target as MacFilePromiseReceiverEntry;
            handle.Free();
            if (entry is null) return;

            var receiver = entry.TakeNativeReceiver();
            if (receiver != IntPtr.Zero) Release(receiver);
            entry.Complete();
        }
        catch
        {
            // 禁止托管异常跨过 [UnmanagedCallersOnly] 边界
        }
        finally
        {
            objc_autoreleasePoolPop(pool);
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    static void OnPromiseFileReceived(IntPtr blockPtr, IntPtr fileUrl, IntPtr nsError)
    {
        var pool = objc_autoreleasePoolPush();
        try
        {
            var block = (FilePromiseReaderBlock*)blockPtr;
            if (block == null) return;
            var handlePtr = System.Threading.Volatile.Read(ref block->Context);
            if (handlePtr == IntPtr.Zero) return;
            var entry = GCHandle.FromIntPtr(handlePtr).Target as MacFilePromiseReceiverEntry;
            if (entry is null) return;

            string? errorMessage = null;
            if (nsError != IntPtr.Zero)
            {
                errorMessage = GetString(Send(nsError, Sel("localizedDescription")), 1024);
                if (string.IsNullOrEmpty(errorMessage)) errorMessage = "AppKit reported an unspecified file promise error.";
            }

            string? filePath = null;
            if (errorMessage is null && fileUrl != IntPtr.Zero)
                filePath = MacStoragePaths.Normalize(GetString(Send(fileUrl, Sel("path")), MacStoragePaths.MaxPathLength));

            entry.OnFileDelivered(filePath, errorMessage);
        }
        catch
        {
            // 禁止托管异常跨过 [UnmanagedCallersOnly] 边界
        }
        finally
        {
            objc_autoreleasePoolPop(pool);
        }
    }

    static void ReleaseReceiver(IntPtr receiver) => Release(receiver);

    static void CountPasteboardItems(IntPtr pasteboard, out int totalItems, out int fileUrlItems)
    {
        totalItems = 0;
        fileUrlItems = 0;
        var items = Send(pasteboard, Sel("pasteboardItems"));
        if (items == IntPtr.Zero) return;

        int count = (int)Math.Min(SendULong(items, Sel("count")), 4096UL);
        totalItems = count;
        var fileUrlType = NewString("public.file-url");
        try
        {
            for (int i = 0; i < count; i++)
            {
                var item = Send(items, Sel("objectAtIndex:"), (long)i);
                if (item == IntPtr.Zero) continue;
                var types = Send(item, Sel("types"));
                if (types != IntPtr.Zero && SendByte(types, Sel("containsObject:"), fileUrlType) != 0)
                    fileUrlItems++;
            }
        }
        finally
        {
            Release(fileUrlType);
        }
    }

    static string[] ReadStringArray(IntPtr array, int maxCount, int maxLength)
    {
        if (array == IntPtr.Zero) return Array.Empty<string>();
        int count = (int)Math.Min(SendULong(array, Sel("count")), (ulong)maxCount);
        if (count == 0) return Array.Empty<string>();
        var list = new List<string>(count);
        for (int i = 0; i < count; i++)
        {
            var value = GetString(Send(array, Sel("objectAtIndex:"), (long)i), maxLength);
            if (!string.IsNullOrEmpty(value)) list.Add(value!);
        }
        return list.ToArray();
    }

    static (string? Mime, string? Ext) ResolveUti(string uti)
    {
        if (!MacStoragePaths.IsValidUniformTypeIdentifier(uti)) return default;
        var utTypeClass = GetUtTypeClass();
        if (utTypeClass == IntPtr.Zero) return default;

        var nsId = NewString(uti);
        try
        {
            var utType = Send(utTypeClass, Sel("typeWithIdentifier:"), nsId);
            if (utType == IntPtr.Zero) return default;
            var mime = GetString(Send(utType, Sel("preferredMIMEType")), 256);
            var ext = GetString(Send(utType, Sel("preferredFilenameExtension")), 64);
            return (mime, ext);
        }
        finally
        {
            Release(nsId);
        }
    }

    static IntPtr GetUtTypeClass()
    {
        if (s_utTypeChecked) return s_utTypeClass;
        lock (s_gate)
        {
            if (s_utTypeChecked) return s_utTypeClass;
            s_utTypeChecked = true;
            var cls = TryClass("UTType");
            if (cls == IntPtr.Zero)
            {
                try { Interop.CG.LoadFramework("/System/Library/Frameworks/UniformTypeIdentifiers.framework/UniformTypeIdentifiers"); }
                catch (DllNotFoundException) { }
                cls = TryClass("UTType");
            }
            s_utTypeClass = cls;
            return cls;
        }
    }

    static bool EnsureRuntimeSupport()
    {
        lock (s_gate)
        {
            if (s_blocksInitialized)
                return s_stackBlockIsa != IntPtr.Zero && s_blockDescriptor != IntPtr.Zero && s_operationQueue != IntPtr.Zero;
            s_blocksInitialized = true;

            if (NativeLibrary.TryLoad("/usr/lib/libSystem.B.dylib", out var lib)
                && NativeLibrary.TryGetExport(lib, "_NSConcreteStackBlock", out var stackIsa)
                && stackIsa != IntPtr.Zero)
            {
                var queue = Send(Send(Class("NSOperationQueue"), Sel("alloc")), Sel("init"));
                if (queue != IntPtr.Zero)
                {
                    SendVoidLong(queue, Sel("setMaxConcurrentOperationCount:"), 4);
                    SendVoidLong(queue, Sel("setQualityOfService:"), NsQualityOfServiceUtility);
                    var queueName = NewString("AwAUI.FilePromises");
                    SendVoid(queue, Sel("setName:"), queueName);
                    Release(queueName);

                    var descriptor = (IntPtr)NativeMemory.Alloc((nuint)sizeof(BlockDescriptorWithCopyDispose));
                    *(BlockDescriptorWithCopyDispose*)descriptor = new BlockDescriptorWithCopyDispose
                    {
                        Reserved = UIntPtr.Zero,
                        Size = (UIntPtr)sizeof(FilePromiseReaderBlock),
                        Copy = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void>)&OnBlockCopy,
                        Dispose = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, void>)&OnBlockDispose,
                    };

                    s_stackBlockIsa = stackIsa;
                    s_blockDescriptor = descriptor;
                    s_operationQueue = queue;
                }
            }

            return s_stackBlockIsa != IntPtr.Zero && s_blockDescriptor != IntPtr.Zero && s_operationQueue != IntPtr.Zero;
        }
    }
}
