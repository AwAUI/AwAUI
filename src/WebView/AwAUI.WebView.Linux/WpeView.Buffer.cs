using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using AwAUI.Linux.Shared;
using AwAUI.Wayland;
using static AwAUI.Wayland.WaylandNative;
using static AwAUI.WebView.Linux.Interop.WpeNative;

namespace AwAUI.WebView.Linux;

internal sealed unsafe partial class WpeView
{
    /// <summary>
    /// 一个 WPEBuffer 对应一份可复用的 wl_buffer。WPE 变更交换链时经 destroy notify
    /// 同步释放导入结果，无需逐帧创建描述符，也不长期持有旧尺寸的缓冲区。
    /// </summary>
    sealed class Buffer
    {
        readonly WpeView _owner;
        readonly PixelSize _size;
        GCHandle _self;
        IntPtr _parameters;
        IntPtr _imported;
        PixelRect _damage;
        WaylandSurface.ShmSlot? _shm;
        bool _triedImport;

        internal Buffer(WpeView owner, IntPtr buffer)
        {
            _owner = owner;
            Handle = buffer;
            _size = new PixelSize(wpe_buffer_get_width(buffer), wpe_buffer_get_height(buffer));
            _self = GCHandle.Alloc(this);
            wpe_buffer_set_user_data(buffer, GCHandle.ToIntPtr(_self), &Destroyed);
        }

        internal IntPtr Handle { get; }
        internal bool Busy { get; set; }

        internal void Prepare(Rectangle* damage, uint count)
        {
            _damage = default;
            if (damage != null && count <= 64)
            {
                var bounds = new PixelRect(0, 0, _size.Width, _size.Height);
                for (uint i = 0; i < count; i++)
                {
                    var r = damage[i];
                    _damage = _damage.Union(new PixelRect(r.X, r.Y, r.Width, r.Height).Intersect(bounds));
                }
            }
            if (!_triedImport)
            {
                _triedImport = true;
                if (g_type_check_instance_is_a(Handle, wpe_buffer_dma_buf_get_type()) != 0 && TryImport()) return;
            }
            Submit();
        }

        bool TryImport()
        {
            uint format = wpe_buffer_dma_buf_get_format(Handle);
            ulong modifier = wpe_buffer_dma_buf_get_modifier(Handle);
            uint planes = wpe_buffer_dma_buf_get_n_planes(Handle);
            IntPtr dmaBuf = _owner._window.HostPlatform.DmaBufForFormat(format, modifier);
            if (planes is 0 or > 4 || dmaBuf == IntPtr.Zero) return false;

            _parameters = MarshalConstructor(dmaBuf, ZWP_LINUX_DMABUF_V1_CREATE_PARAMS,
                WlProtocols.ZwpLinuxBufferParamsV1, wl_proxy_get_version(dmaBuf));
            if (_parameters == IntPtr.Zero) return false;
            if (wl_proxy_add_listener(_parameters, _owner._listeners + 1, GCHandle.ToIntPtr(_self)) != 0)
            {
                DestroyParameters();
                return false;
            }
            for (uint plane = 0; plane < planes; plane++)
            {
                // libwayland 在序列化时复制 fd，原 fd 继续由 WPEBuffer 所有。
                MarshalVoid(_parameters, ZWP_LINUX_BUFFER_PARAMS_V1_ADD,
                    WlArgument.FromFd(wpe_buffer_dma_buf_get_fd(Handle, plane)), WlArgument.FromUint(plane),
                    WlArgument.FromUint(wpe_buffer_dma_buf_get_offset(Handle, plane)),
                    WlArgument.FromUint(wpe_buffer_dma_buf_get_stride(Handle, plane)),
                    WlArgument.FromUint((uint)(modifier >> 32)), WlArgument.FromUint((uint)modifier));
            }

            // 使用异步 create。即使跨 GPU 导入失败，也能退回 wl_shm，不使整个连接因 create_immed 失败而断开。
            MarshalVoid(_parameters, ZWP_LINUX_BUFFER_PARAMS_V1_CREATE,
                WlArgument.FromInt(_size.Width), WlArgument.FromInt(_size.Height), WlArgument.FromUint(format), WlArgument.FromUint(0));
            return true;
        }

        void Imported(IntPtr buffer)
        {
            DestroyParameters();
            if (buffer != IntPtr.Zero)
            {
                if (wl_proxy_add_listener(buffer, _owner._listeners + 3, GCHandle.ToIntPtr(_self)) == 0)
                    _imported = buffer;
                else
                    MarshalDestroy(buffer, WL_BUFFER_DESTROY);
            }
            if (_owner._pending != this) return;
            try { Submit(); }
            catch (Exception ex)
            {
                LogFailure(ex.Message);
                _owner.FinishFrame();
            }
        }

        void Submit()
        {
            if (_imported != IntPtr.Zero)
            {
                if (!_owner._reportedDmaBuf)
                {
                    LinuxDiagnosticsLog.Write("WPE", $"DMA-BUF {_size.Width}x{_size.Height}, modifier=0x{wpe_buffer_dma_buf_get_modifier(Handle):x}");
                    _owner._reportedDmaBuf = true;
                }
                _owner.Present(this, _imported, _size, _damage);
                return;
            }

            if (!_owner._reportedShm)
            {
                LinuxDiagnosticsLog.Write("WPE", $"wl_shm fallback {_size.Width}x{_size.Height}");
                _owner._reportedShm = true;
            }
            // WPE 的 import_to_pixels 返回紧凑、借用的 GBytes。每个交换链槽只分配一次共享内存。
            IntPtr bytes = wpe_buffer_import_to_pixels(Handle, IntPtr.Zero);
            if (bytes == IntPtr.Zero) throw new InvalidOperationException("WPE could not map the buffer for wl_shm.");
            var data = (byte*)g_bytes_get_data(bytes, out nuint length);
            int rowBytes = checked(_size.Width * 4);
            int total = checked(rowBytes * _size.Height);
            if (data == null || _size.IsEmpty || length < (nuint)total)
                throw new InvalidOperationException("Invalid WPE pixel buffer.");
            _shm ??= new WaylandSurface.ShmSlot(null, 0) { BufferReleased = Release };
            _shm.EnsureAllocated(_owner._window.HostPlatform.Shm, _size);
            if (_shm.Stride == rowBytes)
                System.Buffer.MemoryCopy(data, (void*)_shm.Pixels, _shm.ByteSize, total);
            else
                for (int y = 0; y < _size.Height; y++)
                    System.Buffer.MemoryCopy(data + y * rowBytes, (byte*)_shm.Pixels + y * _shm.Stride, _shm.Stride, rowBytes);
            _owner.Present(this, _shm.WlBuffer, _size, _damage);
        }

        void DestroyParameters()
        {
            if (_parameters == IntPtr.Zero) return;
            MarshalDestroy(_parameters, ZWP_LINUX_BUFFER_PARAMS_V1_DESTROY);
            _parameters = IntPtr.Zero;
        }

        void Release()
        {
            if (!Busy) return;
            Busy = false;
            wpe_view_buffer_released(_owner._view, Handle);
        }

        internal void Detach() => wpe_buffer_set_user_data(Handle, IntPtr.Zero, null);

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static void Destroyed(IntPtr data)
        {
            if (GCHandle.FromIntPtr(data).Target is not Buffer slot) return;
            slot._owner._buffers.Remove(slot.Handle);
            slot.DestroyParameters();
            slot._shm?.Dispose();
            if (slot._imported != IntPtr.Zero) MarshalDestroy(slot._imported, WL_BUFFER_DESTROY);
            slot._self.Free();
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        internal static void Created(IntPtr data, IntPtr parameters, IntPtr buffer)
        {
            if (GCHandle.FromIntPtr(data).Target is Buffer slot && slot._parameters == parameters) slot.Imported(buffer);
            else MarshalDestroy(buffer, WL_BUFFER_DESTROY);
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        internal static void Failed(IntPtr data, IntPtr parameters)
        {
            if (GCHandle.FromIntPtr(data).Target is Buffer slot && slot._parameters == parameters) slot.Imported(IntPtr.Zero);
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        internal static void Released(IntPtr data, IntPtr buffer)
        {
            if (GCHandle.FromIntPtr(data).Target is Buffer slot && slot._imported == buffer) slot.Release();
        }
    }
}
