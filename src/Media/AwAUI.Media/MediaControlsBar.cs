using System;
using System.Globalization;
using AwAUI.UI;

namespace AwAUI.Media;

/// <summary>
/// 纯 AwAUI 自绘媒体控制条构建辅助（design/32，D59）：
/// 仅依赖 <see cref="AwAUI.UI"/> 原生节点（<see cref="Div"/> / <see cref="UI.Text"/>），不引入额外控件库依赖；
/// 预缓存静态 <see cref="ClassValue"/> / <see cref="StyleValue"/> 与无装箱时间格式化，最小化高频进度刷新时的堆分配。
/// </summary>
internal static class MediaControlsBar
{
    static readonly ClassValue s_barClass = new("aw-media-controls");
    static readonly ClassValue s_metaClass = new("aw-media-meta");
    static readonly ClassValue s_titleClass = new("aw-media-title");
    static readonly ClassValue s_artistClass = new("aw-media-artist");
    static readonly ClassValue s_rowClass = new("aw-media-controls-row");
    static readonly ClassValue s_playBtnClass = new("aw-media-btn aw-media-play");
    static readonly ClassValue s_muteBtnClass = new("aw-media-btn aw-media-mute");
    static readonly ClassValue s_seekTrackClass = new("aw-media-seek-track");
    static readonly ClassValue s_seekFillClass = new("aw-media-seek-fill");
    static readonly ClassValue s_timeClass = new("aw-media-time");

    static readonly StyleValue s_compactBarStyle = new("display:flex;flex-direction:row;align-items:center;gap:8px;padding:6px 10px;background:#141418;color:#f4f4f5;font-size:12px;");
    static readonly StyleValue s_fullBarStyle = new("display:flex;flex-direction:column;gap:6px;padding:10px 12px;background:#18181b;color:#f4f4f5;border-radius:8px;font-size:13px;");
    static readonly StyleValue s_metaStyle = new("display:flex;flex-direction:row;align-items:center;gap:8px;");
    static readonly StyleValue s_titleStyle = new("font-weight:600;color:#fafafa;");
    static readonly StyleValue s_artistStyle = new("color:#a1a1aa;font-size:12px;");
    static readonly StyleValue s_rowStyle = new("display:flex;flex-direction:row;align-items:center;gap:10px;width:100%;");
    static readonly StyleValue s_playBtnStyle = new("padding:4px 10px;border-radius:4px;background:#27272a;color:#fafafa;cursor:pointer;flex-shrink:0;");
    static readonly StyleValue s_muteBtnStyle = new("padding:4px 8px;border-radius:4px;background:#27272a;color:#fafafa;cursor:pointer;flex-shrink:0;");
    static readonly StyleValue s_seekTrackStyle = new("flex:1;height:6px;border-radius:3px;background:#3f3f46;cursor:pointer;overflow:hidden;position:relative;");
    static readonly StyleValue s_timeStyle = new("color:#d4d4d8;flex-shrink:0;font-size:12px;");

    public static Node Build(
        MediaController controller,
        string? title = null,
        string? artist = null,
        bool compact = false)
    {
        bool playing = controller.State is MediaPlaybackState.Playing or MediaPlaybackState.Buffering;
        double progress = ComputeProgress(controller.Position, controller.Duration);
        string progressPct = (progress * 100.0).ToString("0.#", CultureInfo.InvariantCulture) + "%";
        string timeText = FormatTimePair(controller.Position, controller.Duration);

        var bar = new Div
        {
            Class = s_barClass,
            Role = Role.Group,
            AriaLabel = "Media playback controls",
            Style = compact ? s_compactBarStyle : s_fullBarStyle,
        };

        if (!compact && (!string.IsNullOrEmpty(title) || !string.IsNullOrEmpty(artist)))
        {
            var meta = new Div
            {
                Class = s_metaClass,
                Style = s_metaStyle,
            };
            if (!string.IsNullOrEmpty(title))
            {
                meta.Children.Add(new UI.Text(title)
                {
                    Class = s_titleClass,
                    Style = s_titleStyle,
                });
            }
            if (!string.IsNullOrEmpty(artist))
            {
                meta.Children.Add(new UI.Text(artist)
                {
                    Class = s_artistClass,
                    Style = s_artistStyle,
                });
            }
            bar.Children.Add(meta);
        }

        // compact 模式直接向 bar.Children 添加子元素，省去额外中间容器分配
        NodeList targetChildren;
        if (compact)
        {
            targetChildren = bar.Children;
        }
        else
        {
            var row = new Div
            {
                Class = s_rowClass,
                Style = s_rowStyle,
            };
            bar.Children.Add(row);
            targetChildren = row.Children;
        }

        var playBtn = new Div
        {
            Class = s_playBtnClass,
            Role = Role.Button,
            AriaLabel = playing ? "Pause" : "Play",
            TabIndex = 0,
            Style = s_playBtnStyle,
            OnClick = _ => controller.TogglePlayPause(),
        };
        playBtn.Children.Add(new UI.Text(playing ? "❚❚" : "▶"));
        targetChildren.Add(playBtn);

        var track = new Div
        {
            Class = s_seekTrackClass,
            Role = Role.Slider,
            AriaLabel = "Seek position",
            TabIndex = 0,
            Style = s_seekTrackStyle,
            OnPointerDown = e =>
            {
                if (controller.Duration <= TimeSpan.Zero || e.CurrentTarget is null) return;
                var rect = e.CurrentTarget.GetBoundingClientRect();
                if (rect.Width <= 0) return;
                double ratio = (e.Position.X - rect.X) / rect.Width;
                ratio = Math.Max(0.0, Math.Min(1.0, ratio));
                controller.Seek(TimeSpan.FromTicks((long)(controller.Duration.Ticks * ratio)));
            },
        };
        track.Children.Add(new Div
        {
            Class = s_seekFillClass,
            Style = $"height:100%;width:{progressPct};background:#3b82f6;border-radius:3px;",
        });
        targetChildren.Add(track);

        targetChildren.Add(new UI.Text(timeText)
        {
            Class = s_timeClass,
            Style = s_timeStyle,
        });

        var muteBtn = new Div
        {
            Class = s_muteBtnClass,
            Role = Role.Button,
            AriaLabel = controller.IsMuted ? "Unmute" : "Mute",
            TabIndex = 0,
            Style = s_muteBtnStyle,
            OnClick = _ => controller.IsMuted = !controller.IsMuted,
        };
        muteBtn.Children.Add(new UI.Text(controller.IsMuted ? "🔇" : "🔊"));
        targetChildren.Add(muteBtn);

        return bar;
    }

    public static double ComputeProgress(TimeSpan position, TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero) return 0.0;
        double ratio = position.TotalSeconds / duration.TotalSeconds;
        if (double.IsNaN(ratio) || double.IsInfinity(ratio)) return 0.0;
        return Math.Max(0.0, Math.Min(1.0, ratio));
    }

    /// <summary>计算用于控制条重建节流的量化进度桶（0..1000，对应 0.1% 精度）。</summary>
    public static int ComputeProgressPermille(TimeSpan position, TimeSpan duration) =>
        (int)Math.Round(ComputeProgress(position, duration) * 1000.0);

    /// <summary>无装箱时间格式化（<c>mm:ss</c> 或 <c>h:mm:ss</c>）。</summary>
    public static string FormatTime(TimeSpan time)
    {
        if (time <= TimeSpan.Zero) return "00:00";
        long totalSec = (long)Math.Floor(time.TotalSeconds);
        Span<char> buf = stackalloc char[16];
        int len = WriteTime(buf, totalSec);
#if NET8_0_OR_GREATER
        return new string(buf.Slice(0, len));
#else
        return new string(buf.Slice(0, len).ToArray());
#endif
    }

    static string FormatTimePair(TimeSpan pos, TimeSpan dur)
    {
        long pSec = pos <= TimeSpan.Zero ? 0 : (long)Math.Floor(pos.TotalSeconds);
        long dSec = dur <= TimeSpan.Zero ? 0 : (long)Math.Floor(dur.TotalSeconds);
        Span<char> buf = stackalloc char[36];
        int n = WriteTime(buf, pSec);
        buf[n++] = ' ';
        buf[n++] = '/';
        buf[n++] = ' ';
        n += WriteTime(buf.Slice(n), dSec);
#if NET8_0_OR_GREATER
        return new string(buf.Slice(0, n));
#else
        return new string(buf.Slice(0, n).ToArray());
#endif
    }

    static int WriteTime(Span<char> dst, long totalSec)
    {
        if (totalSec <= 0)
        {
            dst[0] = '0'; dst[1] = '0'; dst[2] = ':'; dst[3] = '0'; dst[4] = '0';
            return 5;
        }
        long hours = totalSec / 3600;
        int minutes = (int)((totalSec % 3600) / 60);
        int seconds = (int)(totalSec % 60);
        int idx = 0;
        if (hours > 0)
        {
            idx += WriteUInt(dst, hours);
            dst[idx++] = ':';
        }
        dst[idx++] = (char)('0' + (minutes / 10));
        dst[idx++] = (char)('0' + (minutes % 10));
        dst[idx++] = ':';
        dst[idx++] = (char)('0' + (seconds / 10));
        dst[idx++] = (char)('0' + (seconds % 10));
        return idx;
    }

    static int WriteUInt(Span<char> dst, long value)
    {
        Span<char> tmp = stackalloc char[20];
        int count = 0;
        do
        {
            tmp[count++] = (char)('0' + (value % 10));
            value /= 10;
        } while (value > 0);
        for (int i = 0; i < count; i++) dst[i] = tmp[count - 1 - i];
        return count;
    }
}
