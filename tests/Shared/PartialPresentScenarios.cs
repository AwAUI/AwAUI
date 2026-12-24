using System;
using System.Collections.Generic;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Render.Gpu;
using AwAUI.Render.Rhi;
using AwAUI.RenderTests;

namespace AwAUI.Tests.Shared;

/// <summary>
/// 窗口画面的局部重画：交换链图像每帧轮换且内容未定义，局部帧之后呈现的画面仍必须与整帧重画逐字节相同。
/// 由各图形 API 的测试项目在真实设备上运行；交换链用一组离屏纹理代替，取得时先涂满垃圾颜色。
/// </summary>
public static class PartialPresentScenarios
{
    const int Width = 360, Height = 240;

    /// <summary>一块独立的内容。<see cref="Ink"/> 覆盖它可能画到的全部像素（逻辑坐标）。</summary>
    readonly record struct Item(int Kind, int Seed, Rect Box)
    {
        public Rect Ink => Kind == ShadowKind ? Box.Inflate(44, 44) : Box;

        public void Draw(DrawingContext dc)
        {
            var rng = new Random(Seed);
            Color C(int alpha = 255) => Color.FromRgba((byte)rng.Next(256), (byte)rng.Next(256), (byte)rng.Next(256), (byte)alpha);
            var b = Box;
            switch (Kind)
            {
                case 0:
                    dc.FillRect(b, C(rng.Next(2) == 0 ? 255 : 140));
                    break;
                case 1:
                    dc.FillRoundRect(new RoundRect(b, 7), C());
                    dc.StrokeRoundRect(new RoundRect(b.Inflate(-1.5f, -1.5f), 6), C(), new Stroke(1.25f));
                    break;
                case 2:
                    dc.Save();
                    dc.ClipRect(b);
                    dc.DrawGlyphRun(TextScenes.Run(s_texts[rng.Next(s_texts.Length)], 11 + rng.Next(7)), new Point(b.X + 2.3f, b.Y + 16.4f), C());
                    dc.Restore();
                    break;
                case 3:
                    dc.FillRect(b, new Paint(new LinearGradientBrush(new Point(b.X, b.Y), new Point(b.Right, b.Bottom), [new GradientStop(0, C()), new GradientStop(1, C(90))])));
                    break;
                case 4:
                    dc.FillPath(new PathBuilder().MoveTo(b.X, b.Bottom).LineTo(b.X + b.Width / 2, b.Y).LineTo(b.Right, b.Bottom - 5).Close().ToPath(), C(200));
                    break;
                case ShadowKind:
                    dc.DrawBoxShadow(new RoundRect(b, 9), new BoxShadow(0, 4, 4 + rng.Next(14), 0, C(120)));
                    dc.FillRoundRect(new RoundRect(b, 9), C());
                    break;
                case 6:
                    dc.Save();
                    dc.ClipRoundRect(new RoundRect(b, 10));
                    dc.DrawImage(s_images[rng.Next(s_images.Length)], b);
                    dc.Restore();
                    break;
                case 7:
                    dc.PushLayer(new LayerOptions(0.3f + rng.NextSingle() * 0.6f, BlendMode.SrcOver, b));
                    dc.FillRect(new Rect(b.X, b.Y, b.Width * 0.7f, b.Height), C());
                    dc.FillRect(new Rect(b.X + b.Width * 0.3f, b.Y + 3, b.Width * 0.7f, b.Height - 3), C());
                    dc.PopLayer();
                    break;
                case 8:
                    // 两层圆角裁剪：蒙版会缓存，局部帧只需要它的一部分
                    dc.Save();
                    dc.ClipRoundRect(new RoundRect(b, 12));
                    dc.ClipRoundRect(new RoundRect(new Rect(b.X + 3, b.Y + 2, b.Width - 5, b.Height - 6), 9));
                    dc.FillRect(b, C());
                    dc.FillRect(new Rect(b.X, b.Y + b.Height / 2, b.Width, b.Height), C(150));
                    dc.Restore();
                    break;
                case 5:
                    dc.FillRect(b, new Paint(new SolidColorBrush(C(220)), rng.Next(2) == 0 ? BlendMode.Multiply : BlendMode.Difference));
                    break;
                default:
                    dc.Save();
                    dc.ClipRect(b);
                    dc.Translate(b.X, b.Y);
                    dc.DrawDisplayList(new DisplayListFuzzer(Seed).Build(14));
                    dc.Restore();
                    break;
            }
        }
    }

    const int PlainKinds = 9, ShadowKind = 9, FuzzKind = 10;

    static readonly string[] s_texts = ["Partial 局部重画", "public sealed class T", "验证 9:41 AM", "wiffle — ffi"];
    static readonly Bitmap[] s_images = [TestImages.Checker(7, 5), TestImages.Stripes(64, 40)];

    static Item NextItem(Random rng, Content content)
    {
        float w = 18 + rng.NextSingle() * 90, h = 14 + rng.NextSingle() * 50;
        int kind = content != Content.Plain && rng.Next(5) == 0 ? (content == Content.Shadows ? ShadowKind : FuzzKind) : rng.Next(PlainKinds);
        return new Item(kind, rng.Next(), new Rect(rng.NextSingle() * (Width - w), rng.NextSingle() * (Height - h), w, h));
    }

    static DisplayList Draw(List<Item> items, Color background)
    {
        var dc = new DrawingContext();
        dc.FillRect(new Rect(0, 0, Width, Height), background);
        foreach (var item in items) item.Draw(dc);
        return dc.Finish();
    }

    public enum Content
    {
        /// <summary>文字、路径、渐变、图片、图层、嵌套裁剪与混合模式。路径蒙版的覆盖率按裁剪范围累加，可能相差一级。</summary>
        Plain,
        /// <summary>阴影先解析求值，出现几帧之后改用烘焙的蒙版，几层半透明阴影叠在一起时相差几级。</summary>
        Shadows,
        /// <summary>模糊测试生成的极端内容，含滤镜图层。</summary>
        Fuzz,
    }

    /// <summary>随机场景里每帧换掉几块内容，只上报它们的区域。中间夹杂整帧、丢帧与缓存清空。返回与整帧重画的最大差别。</summary>
    public static int Random_changes(GpuDevice device, int seed, double scale, bool copyable, Content content, int tolerance = 0, LcdPixelGeometry lcd = LcdPixelGeometry.Unknown)
    {
        var rng = new Random(seed);
        using var stage = new Stage(device, scale, copyable, lcd) { Tolerance = tolerance };
        var items = new List<Item>();
        for (int i = 0; i < 26; i++) items.Add(NextItem(rng, content));
        var background = Color.FromRgb(246, 247, 250);
        stage.Present(Draw(items, background), null, "first");

        var damage = new List<PixelRect>();
        for (int frame = 0; frame < 40; frame++)
        {
            string what = $"seed {seed} frame {frame}";
            damage.Clear();
            int changes = 1 + rng.Next(3);
            for (int i = 0; i < changes; i++)
            {
                int index = rng.Next(items.Count);
                Add(items[index].Ink);
                items[index] = rng.Next(3) == 0 ? NextItem(rng, content) : items[index] with { Seed = rng.Next() };
                Add(items[index].Ink);
            }
            var list = Draw(items, background);
            stage.Describe = (x, y) => string.Join(' ', items.FindAll(i => i.Ink.Inflate(1, 1).Contains(new Point((float)(x / scale), (float)(y / scale)))).ConvertAll(i => $"{i.Kind}@{i.Box}"));
            switch (rng.Next(20))
            {
                case 0:
                    stage.Present(list, null, what + " full");
                    break;
                case 1:
                    stage.Drop(list, damage);
                    // 宿主对没有呈现的帧按整帧重画重试
                    stage.Present(list, null, what + " after drop");
                    break;
                case 2:
                    stage.Backend.TrimMemory(aggressive: true);
                    stage.Present(list, damage, what + " after trim");
                    break;
                case 3:
                    stage.Backend.InvalidateDeviceResources();
                    stage.Present(list, damage, what + " after invalidate");
                    break;
                default:
                    stage.Present(list, damage, what);
                    break;
            }
        }
        if (stage.PartialFrames < 22) throw new InvalidOperationException($"seed {seed}: only {stage.PartialFrames} frames were redrawn partially.");
        return stage.WorstDifference;

        void Add(Rect ink)
        {
            var px = PixelRect.RoundOut(new Rect((float)(ink.X * scale), (float)(ink.Y * scale), (float)(ink.Width * scale), (float)(ink.Height * scale)))
                .Intersect(stage.Full);
            if (!px.IsEmpty) damage.Add(px);
        }
    }

    /// <summary>
    /// 窗口里有一块被清成透明，它之后的 LCD 文字退回灰度：判断依据是整帧的绘制顺序，局部帧看不到区域外的那块透明，
    /// 同一行字的两半会用上不同的抗锯齿。
    /// </summary>
    public static void Lcd_text_keeps_one_antialiasing_mode(GpuDevice device, double scale)
    {
        using var stage = new Stage(device, scale, copyable: true, LcdPixelGeometry.Rgb) { Tolerance = 1 };
        for (int frame = 0; frame < 175; frame++)
        {
            var dc = new DrawingContext();
            dc.FillRect(new Rect(0, 0, Width, Height), Color.White);
            // 前 30 帧没有透明区域，中间 70 帧有，之后又没有：局部重画要能恢复
            if (frame is >= 30 and < 100) dc.FillRect(new Rect(150, 40, 60, 60), new Paint(Color.Transparent, BlendMode.Src));
            dc.DrawGlyphRun(TextScenes.Run("The quick brown fox jumps over", 15), new Point(20, 70), Color.Black);
            dc.FillRect(new Rect(30 + frame % 40 * 2, 50, 2, 26), Color.FromRgb(200, 40, 40));
            var damage = new List<PixelRect>();
            if (frame is 30 or 100) damage.Add(Px(150, 40, 60, 60));
            damage.Add(Px(28, 48, 86, 30));
            // 透明区域刚出现的那一帧，跨在受损区域边缘的一个字母还留着旧的一半；从下一帧起一致
            if (frame == 30) stage.PresentUnchecked(dc.Finish(), damage);
            else stage.Present(dc.Finish(), damage, $"frame {frame}");
        }
        if (stage.PartialFrames < 40) throw new InvalidOperationException($"Only {stage.PartialFrames} frames were redrawn partially.");

        PixelRect Px(float x, float y, float w, float h) =>
            PixelRect.RoundOut(new Rect((float)(x * scale), (float)(y * scale), (float)(w * scale), (float)(h * scale)));
    }

    /// <summary>滚动：平移已有像素，再补画露出的条带、滚动条与同一帧里的其他变化。不支持平移的设备整帧重画。</summary>
    public static void Scrolling_matches_a_full_redraw(GpuDevice device, double scale, bool copyable)
    {
        var rng = new Random(7);
        using var stage = new Stage(device, scale, copyable, LcdPixelGeometry.Unknown);
        int offset = 0, spin = 0;
        stage.Present(Page(offset, spin), null, "first");
        for (int frame = 0; frame < 50; frame++)
        {
            int next = Math.Clamp(offset + rng.Next(-24, 25), 0, 400);
            if (frame % 3 == 0) spin++;
            int dy = (int)Math.Round((offset - next) * scale);
            // 平移量必须是整数个设备像素，否则行会落在不同的子像素上
            if (Math.Abs((offset - next) * scale - dy) > 1e-6) continue;
            int viewportHeight = (int)(200 * scale), viewportWidth = (int)(300 * scale);
            var spinner = new PixelRect((int)(310 * scale), (int)(210 * scale), (int)(24 * scale) + 1, (int)(24 * scale) + 1);
            var list = Page(next, spin);
            if (dy == 0)
            {
                stage.Present(list, [spinner], $"frame {frame}");
            }
            else
            {
                var source = new PixelRect(0, Math.Max(-dy, 0), viewportWidth, viewportHeight - Math.Abs(dy));
                var strip = new PixelRect(0, dy > 0 ? 0 : viewportHeight + dy, viewportWidth, Math.Abs(dy));
                stage.Present(list, [strip, spinner], $"frame {frame} dy {dy}", new FramebufferShift(source, 0, dy), new PixelRect(0, 0, viewportWidth, viewportHeight));
            }
            offset = next;
        }

        static DisplayList Page(int offset, int spin)
        {
            var dc = new DrawingContext();
            dc.FillRect(new Rect(0, 0, Width, Height), Color.White);
            dc.Save();
            dc.ClipRect(new Rect(0, 0, 300, 200));
            for (int i = 0; i < 40; i++)
            {
                float y = i * 16 - offset;
                if (y < -16 || y > 200) continue;
                dc.FillRoundRect(new RoundRect(new Rect(6, y + 1, 220 + i % 5 * 8, 13), 4), Color.FromRgb((byte)(i * 6), 120, 200));
                dc.DrawGlyphRun(TextScenes.Run(s_texts[i % s_texts.Length], 11), new Point(12, y + 12), Color.Black);
            }
            dc.Restore();
            dc.FillCircle(new Point(322, 222), 6 + spin % 5, Color.FromRgb((byte)(spin * 40), 60, 90));
            return dc.Finish();
        }
    }

    /// <summary>
    /// 模糊内容只有一部分落在受损区域里：局部帧不能在区域边缘留下接缝。背景滤镜读取已画好的像素，
    /// 渲染管线保证受损区域一旦触及它的读取范围就包含整个范围（<c>RenderPipeline.ExpandBackdropDamage</c>），这里照做。
    /// </summary>
    public static int Partial_blur_difference(GpuDevice device, double scale, bool backdrop)
    {
        using var stage = new Stage(device, scale, copyable: false, LcdPixelGeometry.Unknown) { Tolerance = 255 };
        int tick = 0;
        stage.Present(Scene(tick), null, "first");
        for (tick = 1; tick < 24; tick++)
        {
            // 光标在模糊内容上方闪烁：受损区域只是它的一小块
            float x = 50 + tick * 7;
            var damage = new List<PixelRect>
            {
                PixelRect.RoundOut(new Rect((float)((x - 7) * scale), (float)(96 * scale), (float)(3 * scale), (float)(18 * scale))),
                PixelRect.RoundOut(new Rect((float)(x * scale), (float)(96 * scale), (float)(3 * scale), (float)(18 * scale))),
            };
            if (backdrop) damage = [PixelRect.RoundOut(new Rect((float)((40 - 27) * scale), (float)((70 - 27) * scale), (float)((200 + 54) * scale), (float)((60 + 54) * scale))).Intersect(stage.Full)];
            stage.Present(Scene(tick), damage, $"tick {tick}");
        }
        if (stage.PartialFrames < 20) throw new InvalidOperationException($"Only {stage.PartialFrames} frames were redrawn partially.");
        return stage.WorstDifference;

        DisplayList Scene(int t)
        {
            var dc = new DrawingContext();
            dc.FillRect(new Rect(0, 0, Width, Height), new Paint(new LinearGradientBrush(new Point(0, 0), new Point(Width, Height),
                [new GradientStop(0, Color.FromRgb(250, 230, 200)), new GradientStop(1, Color.FromRgb(60, 90, 200))])));
            for (int i = 0; i < 12; i++) dc.FillRect(new Rect(i * 30, 60, 14, 90), Color.FromRgb((byte)(i * 20), (byte)(255 - i * 20), 90));
            var glass = new RoundRect(new Rect(40, 70, 200, 60), 16);
            if (backdrop)
            {
                dc.DrawBackdrop(glass, new Filter(FilterOperation.Blur(9)), 1f);
                dc.FillRoundRect(glass, new Color(1, 1, 1, 0.3f));
            }
            else
            {
                dc.PushLayer(new LayerOptions(0.9f, BlendMode.SrcOver, null, new Filter(FilterOperation.Blur(6))));
                dc.FillRoundRect(glass, Color.FromRgb(30, 140, 90));
                dc.FillRect(new Rect(60, 90, 40, 40), Color.White);
                dc.PopLayer();
            }
            dc.FillRect(new Rect(50 + t * 7, 97, 2, 16), Color.Black);
            return dc.Finish();
        }
    }

    /// <summary>一个被测窗口与一个总是整帧重画的参照。</summary>
    sealed class Stage : IDisposable
    {
        readonly double _scale;
        readonly RenderTarget _window;
        readonly GpuRenderBackend _referenceBackend;
        readonly RenderTarget _reference;
        readonly MemorySurfaceDevice _device, _referenceDevice;
        readonly byte[] _actual, _expected;

        public Stage(GpuDevice device, double scale, bool copyable, LcdPixelGeometry lcd)
        {
            _scale = scale;
            var size = new PixelSize((int)(Width * scale), (int)(Height * scale));
            Full = new PixelRect(0, 0, size.Width, size.Height);
            var surface = new MemorySurface(size, scale, lcd);
            _device = new MemorySurfaceDevice(device, size, copyable);
            Backend = new GpuRenderBackend(_device, ownsDevice: false);
            _window = Backend.CreateRenderTarget(surface);
            _referenceDevice = new MemorySurfaceDevice(device, size, copyable);
            _referenceBackend = new GpuRenderBackend(_referenceDevice, ownsDevice: false);
            _reference = _referenceBackend.CreateRenderTarget(surface);
            _actual = new byte[size.Width * size.Height * 4];
            _expected = new byte[_actual.Length];
        }

        public GpuRenderBackend Backend { get; }
        public PixelRect Full { get; }
        public Func<int, int, string>? Describe { get; set; }
        public int Tolerance { get; init; }
        public int WorstDifference { get; private set; }
        public int PartialFrames => _device.PartialPasses;

        public void Drop(DisplayList list, List<PixelRect> damage)
        {
            _device.Swapchain!.Unavailable = true;
            Render(list, damage, null, null);
            _device.Swapchain.Unavailable = false;
            if (_window.LastFramePresented) throw new InvalidOperationException("The dropped frame was reported as presented.");
        }

        public void PresentUnchecked(DisplayList list, List<PixelRect> damage) => Render(list, damage, null, null);

        public void Present(DisplayList list, List<PixelRect>? damage, string what, FramebufferShift? shift = null, PixelRect? extra = null)
        {
            Render(list, damage, shift, extra);
            if (!_window.LastFramePresented) throw new InvalidOperationException(what + ": the frame was not presented.");
            _device.Swapchain!.Read(_actual);
            _reference.Render(list, new RenderOptions(Color.White));
            _referenceDevice.Swapchain!.Read(_expected);
            int worst = 0, at = 0;
            for (int i = 0; i < _actual.Length; i++)
            {
                int d = Math.Abs(_actual[i] - _expected[i]);
                if (d > worst) (worst, at) = (d, i / 4);
            }
            WorstDifference = Math.Max(WorstDifference, worst);
            if (worst > Tolerance)
                throw new InvalidOperationException($"{what}: differs from a full redraw by {worst} at ({at % Full.Width}, {at / Full.Width}); scale {_scale}, damage {(damage is null ? "none" : string.Join(' ', damage))}; content there: {Describe?.Invoke(at % Full.Width, at / Full.Width)}");
        }

        void Render(DisplayList list, List<PixelRect>? damage, FramebufferShift? shift, PixelRect? extra)
        {
            if (damage is not { Count: > 0 })
            {
                _window.Render(list, new RenderOptions(Color.White));
                return;
            }
            var bounds = extra ?? damage[0];
            foreach (var rect in damage) bounds = bounds.Union(rect);
            _window.Render(list, new RenderOptions(Color.White, bounds, shift, damage));
        }

        public void Dispose()
        {
            _window.Dispose();
            _reference.Dispose();
            Backend.Dispose();
            _referenceBackend.Dispose();
        }
    }

    sealed class MemorySurface(PixelSize size, double scale, LcdPixelGeometry lcd) : NativeSurface, ISoftwareLcdTextSurface
    {
        public override PixelSize Size => size;
        public override double Scale => scale;
        public LcdPixelGeometry LcdPixelGeometry => lcd;
    }

    /// <summary>三张轮换的离屏纹理。每次取得都先涂满不同的颜色：没有被本帧写到的像素立刻暴露。</summary>
    sealed class MemorySwapchain : GpuSwapchain
    {
        readonly GpuTexture[] _images = new GpuTexture[3];
        readonly GpuDevice _device;
        int _next;
        GpuTexture? _last;

        public MemorySwapchain(GpuDevice device, PixelSize size, bool copyable)
        {
            _device = device;
            Size = size;
            SupportsCopy = copyable;
            for (int i = 0; i < _images.Length; i++)
                _images[i] = device.CreateTexture(new GpuTextureDesc(size.Width, size.Height, Format, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled, "test swapchain image"));
        }

        public bool Unavailable;
        public override PixelSize Size { get; }
        public override GpuTextureFormat Format => GpuTextureFormat.Bgra8Unorm;
        public override bool SupportsCopy { get; }
        public override void Resize(PixelSize size) => throw new NotSupportedException();

        public override GpuTexture? AcquireNextTexture()
        {
            if (Unavailable) return null;
            _last = _images[_next];
            _next = (_next + 1) % _images.Length;
            using var commands = _device.BeginCommands();
            commands.BeginRenderPass(new GpuRenderPassDesc(_last, GpuLoadAction.Clear, _next switch { 0 => Color.FromRgb(255, 0, 255), 1 => Color.FromRgb(0, 255, 0), _ => Color.Black })).End();
            commands.Submit();
            return _last;
        }

        public void Read(byte[] pixels)
        {
            GpuReadback readback;
            using (var commands = _device.BeginCommands())
            {
                readback = commands.ReadTexture(_last!, new PixelRect(0, 0, Size.Width, Size.Height));
                commands.Submit();
            }
            using (readback) readback.CopyTo(pixels, Size.Width * 4);
        }

        protected override void Release()
        {
            foreach (var image in _images) image.Dispose();
        }
    }

    /// <summary>委托给真实设备，只把交换链换成 <see cref="MemorySwapchain"/>，并统计画进常驻副本的局部通道。</summary>
    sealed class MemorySurfaceDevice(GpuDevice inner, PixelSize size, bool copyable) : GpuDevice
    {
        GpuTexture? _contents;
        public MemorySwapchain? Swapchain { get; private set; }
        public int PartialPasses;
        public override string Name => inner.Name;
        public override string Api => inner.Api;
        public override GpuCapabilities Capabilities => inner.Capabilities;
        public override int TextureUploadCallCost => inner.TextureUploadCallCost;
        public override GpuTexture CreateTexture(in GpuTextureDesc desc)
        {
            var texture = inner.CreateTexture(desc);
            if (desc.Label == "AwAUI window contents") _contents = texture;
            return texture;
        }

        public override GpuSwapchain CreateSwapchain(NativeSurface surface) => Swapchain = new MemorySwapchain(inner, size, copyable);
        public override GpuCommandList BeginCommands() => new Commands(this, inner.BeginCommands());
        public override void WaitIdle() => inner.WaitIdle();
        public override void TrimMemory(bool aggressive = false) => inner.TrimMemory(aggressive);
        public override void Dispose() { }

        sealed class Commands(MemorySurfaceDevice owner, GpuCommandList list) : GpuCommandList
        {
            bool _counted;
            public override GpuBufferRange Upload(ReadOnlySpan<byte> data, int alignment = 256) => list.Upload(data, alignment);
            public override void UploadTexture(GpuTexture texture, PixelRect region, ReadOnlySpan<byte> data, int rowBytes) => list.UploadTexture(texture, region, data, rowBytes);
            public override void CopyTexture(GpuTexture source, PixelRect sourceRect, GpuTexture destination, int destinationX, int destinationY) =>
                list.CopyTexture(source, sourceRect, destination, destinationX, destinationY);

            public override GpuRenderPass BeginRenderPass(in GpuRenderPassDesc desc)
            {
                if (!_counted && ReferenceEquals(desc.Target, owner._contents))
                {
                    // 整帧重画副本时先清屏；局部帧保留它原有的内容
                    _counted = true;
                    if (desc.Load == GpuLoadAction.Load) owner.PartialPasses++;
                }
                return list.BeginRenderPass(desc);
            }

            public override void Present(GpuSwapchain swapchain) { }
            public override GpuReadback ReadTexture(GpuTexture texture, PixelRect rect) => list.ReadTexture(texture, rect);
            public override GpuSubmission Submit() => list.Submit();
            public override void Dispose() => list.Dispose();
        }
    }
}
