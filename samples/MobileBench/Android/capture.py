#!/usr/bin/env python3
"""运行已安装的 MobileBench，并独立采集 Android SurfaceView 的呈现间隔。"""

import argparse
import json
import math
import re
import shlex
import subprocess
import time
from pathlib import Path

PACKAGE = 'com.awaui.mobilebench'
# 新系统把窗口标识也放进图层名。--latency 要求完整名字，不能只传 SurfaceView 后缀。
LAYER = re.compile(r'(?:\b[0-9a-fA-F]{1,8} )?SurfaceView\[com\.awaui\.mobilebench/[^\]]+\]\(BLAST\)#\d+')


def parse_latency(lines):
    # SurfaceFlinger 环形记录：desiredPresentTime、actualPresentTime、frameReadyTime。
    # 未完成的 fence 是 INT64_MAX；ready 也可能单独缺失，不能因此删掉一次真实呈现。
    batch = {}
    for line in lines:
        fields = line.split()
        if len(fields) != 3 or not fields[1].isdigit():
            continue
        present = int(fields[1])
        if 0 < present < 2**63 - 1:
            ready = int(fields[2]) if fields[2].isdigit() else 0
            if 0 < ready <= present:
                batch[present] = ready
            else:
                batch.setdefault(present, None)
    return batch


def summarize(scenario, presents, period):
    # 帧钟和呈现之间有排队延迟，避开场景切换的两端；不假设帧 ID 一一对应。
    start = scenario['startTickNs'] + 6 * period
    end = scenario['endTickNs'] - 6 * period
    ts = sorted(t for t in presents if start <= t <= end)
    if len(ts) < 2:
        raise ValueError('场景内没有足够的呈现时间戳: ' + scenario['name'])
    intervals = sorted(b - a for a, b in zip(ts, ts[1:]))
    count = len(intervals)
    waits = sorted(t - presents[t] for t in ts if presents[t] is not None)
    return {
        'name': scenario['name'], 'intervals': count,
        'presentFps': round(count * 1e9 / (ts[-1] - ts[0]), 2),
        **{f'p{p}Ms': round(intervals[math.ceil(count * p / 100) - 1] / 1e6, 3) for p in (50, 95, 99)},
        'p999Ms': round(intervals[(count * 999 - 1) // 1000] / 1e6, 3),
        'maxMs': round(intervals[-1] / 1e6, 3),
        'longIntervals': sum(d > 1.5 * period for d in intervals),
        'overTwoAndHalfPeriods': sum(d > 2.5 * period for d in intervals),
        'underHalfPeriod': sum(d < 0.5 * period for d in intervals),
        'readySamples': len(waits),
        **{f'readyToPresentP{p}Ms': round(waits[math.ceil(len(waits) * p / 100) - 1] / 1e6, 3)
           if waits else None for p in (50, 99)},
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--serial', help='adb 设备序列号')
    parser.add_argument('--backend', choices=['gpu', 'software'], default='gpu')
    single = parser.add_mutually_exclusive_group()
    single.add_argument('--fast-only', action='store_true', help='只测 200 项极速滚动，预热 120 帧')
    single.add_argument('--counter-only', action='store_true', help='只测计数器增量更新，预热 120 帧')
    parser.add_argument('--samples', action='store_true', help='在应用 JSON 中保留每帧工作时间（微秒）')
    parser.add_argument('--frames', type=int, default=720)
    parser.add_argument('--out', type=Path, default=Path('artifacts/mobile-perf'))
    args = parser.parse_args()
    if not 30 <= args.frames <= 36000:
        parser.error('--frames 必须介于 30 和 36000 之间')
    adb = ['adb'] + (['-s', args.serial] if args.serial else [])

    def shell(command):
        return subprocess.check_output([*adb, 'shell', command], text=True, timeout=15).strip()

    component = shell('cmd package resolve-activity --brief ' + PACKAGE).split('\n')[-1]
    if not component.startswith(PACKAGE + '/'):
        parser.error('未找到 MobileBench，请先安装 Release APK')
    args.out.mkdir(parents=True, exist_ok=True)
    prefix = args.out / f'{time.strftime("%Y%m%d-%H%M%S")}-{args.backend}'
    remote = f'/sdcard/Android/data/{PACKAGE}/files/bench-{args.backend}.json'
    # 强制重启时上一个 BLAST 层可能仍在退出动画中，不能采到它的时间戳。
    old = set(LAYER.findall(shell('dumpsys SurfaceFlinger --list')))
    shell(f'am force-stop {PACKAGE} && rm -f {remote}')
    extra = ' --ez fastOnly true' if args.fast_only else ''
    if args.counter_only:
        extra += ' --ez counterOnly true'
    if args.samples:
        extra += ' --ez includeSamples true'
    shell(f'am start -n {shlex.quote(component)} --es backend {args.backend} --ei frames {args.frames}{extra}')

    layer = None
    poll_seconds = 0.15
    periods, presents = set(), {}
    deadline = time.monotonic() + 60 + 6 * args.frames / 10
    while time.monotonic() < deadline:
        if not layer:
            matches = set(LAYER.findall(shell('dumpsys SurfaceFlinger --list'))) - old
            if len(matches) == 1:
                layer = matches.pop()
        # 先检查应用是否完成，再读本轮合成器记录。高负载下两次 adb 调用间可能跨过数次刷新；
        # 反过来检查会在 JSON 刚写完时提前退出，漏掉尾部呈现。仍严格校验覆盖范围和连续性。
        done = shell(f'test -s {remote} && echo ready || echo waiting') == 'ready'
        if layer:
            lines = shell('dumpsys SurfaceFlinger --latency ' + shlex.quote(layer)).splitlines()
            if lines and lines[0].isdigit() and int(lines[0]) > 0:
                batch = parse_latency(lines[1:])
                # 有的系统只保留 64 帧，120 Hz 下 0.53 秒就会覆盖。给 adb 调度留出半个环的余量。
                poll_seconds = min(0.4, max(0.05, (len(lines) - 1) * int(lines[0]) / 2e9))
                # 初次绘制之前空环形表可能报告空闲刷新率。出现有效呈现后仍严格拒绝混频。
                if batch or presents:
                    periods.add(int(lines[0]))
                if presents and batch and presents.keys().isdisjoint(batch):
                    # 不能跨缺口计算间隔。只保留末段，下面仍要求它覆盖整个测量窗口；
                    # 在应用启动/预热阶段溢出不影响之后的完整样本。
                    presents.clear()
                for t, ready in batch.items():
                    if ready is not None or t not in presents:
                        presents[t] = ready
        if done:
            break
        time.sleep(poll_seconds)
    else:
        raise SystemExit('未等到基准结果，请检查 adb logcat -s AwAUIBench AndroidRuntime')

    data = json.loads(shell('cat ' + remote))
    prefix.with_suffix('.json').write_text(json.dumps(data, indent=2) + '\n')
    print('应用统计:', prefix.with_suffix('.json'))
    if not presents or len(periods) != 1:
        raise SystemExit('未得到连续、单一刷新周期的呈现记录，不推算合成器帧率。')
    period = periods.pop()
    scenarios = data['scenarios']
    if args.fast_only and [s['name'] for s in scenarios] != ['feed_fast_200']:
        raise SystemExit('APK 未按要求只运行极速滚动场景，请检查版本。')
    if args.counter_only and [s['name'] for s in scenarios] != ['counter_incremental']:
        raise SystemExit('APK 未按要求只运行计数器场景，请检查版本。')
    if args.samples and any(len(s.get('workSamplesUs', ())) != s['frames'] for s in scenarios):
        raise SystemExit('逐帧工作时间缺失，请检查 APK 版本。')
    if min(presents) > scenarios[0]['startTickNs'] + 6 * period or max(presents) < scenarios[-1]['endTickNs'] - 6 * period:
        raise SystemExit('合成器记录没有覆盖完整测量时段，保留应用统计。')
    try:
        rows = [summarize(s, presents, period) for s in scenarios]
    except ValueError as error:
        raise SystemExit(str(error)) from error
    timestamps = sorted(presents)
    output = {'layer': layer, 'periodNs': period, 'scenarios': rows, 'presentNs': timestamps,
              'readyNs': [presents[t] for t in timestamps]}
    prefix.with_suffix('.sf.json').write_text(json.dumps(output, indent=2) + '\n')
    print('合成器统计:', prefix.with_suffix('.sf.json'))
    target = data.get('targetHz')
    for scenario, row in zip(scenarios, rows):
        print(f"{row['name']:20} {row['presentFps']:6.2f} fps  P99 {row['p99Ms']:6.2f} ms  P99.9 {row['p999Ms']:6.2f} ms  "
              f"长间隔 {row['longIntervals']}/{row['intervals']}")
        # 合成器周期仍为 8.33 ms 时，应用回调也可能只有约 60 Hz。保留慢帧，不推断是降频还是积压。
        median = scenario.get('intervalP50Ms')
        if target and median and median * target > 1500:
            print(f"  注意：目标 {target} Hz，帧钟间隔中位数 {median:.3f} ms，超过 1.5 个目标周期。"
                  "请在运行中检查 dumpsys display 的 renderFrameRate 和系统负载。")


if __name__ == '__main__':
    main()
