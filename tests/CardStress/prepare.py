"""Materialize the retained card workload without modifying the reference suite."""
import argparse
import hashlib
from pathlib import Path

HERE = Path(__file__).resolve().parent
ORIGINAL = '1ee996071393e1c09222eb5f6150c239dee38934afd973000c348eec85e5566d'
SCALED = '092d1c1ff7fda41049894c589f71dc6864fa10a63225d0d78bd1c3e0fd8561f6'


def prepare(source, output):
    data = source.read_bytes()
    digest = hashlib.sha256(data).hexdigest()
    if digest not in (ORIGINAL, SCALED):
        raise SystemExit(f'Unknown reference workload: {digest}')
    text = data.decode('utf-8')
    if digest == ORIGINAL:
        text = text.replace('new CardItem[200]', 'new CardItem[CardCount]')
        text = text.replace('i < 200;', 'i < _cards.Length;').replace('r < 50;', 'r < _cards.Length / 4;')
        text = text.replace('"Stress (200)"', 'StressTitle').replace('"Grid (200)"', 'GridTitle')
        start = text.index('    private Div BuildCards')
        text = text[:start] + '''    private static readonly int CardCount =
        int.TryParse(Environment.GetEnvironmentVariable("TOY_CARDS"), out var n)
        && n is >= 4 and <= 6400 && n % 4 == 0 ? n : 200;
    private static readonly string StressTitle = $"Stress ({CardCount})", GridTitle = $"Grid ({CardCount})";

''' + text[start:]
    # Keep the original intrinsic minimum on narrow viewports. At 1000px each
    # of four tracks already has room for the full 195px meter plus padding.
    text = text.replace('        .card-sel {',
                        '        @media (min-width: 1000px) { .card { min-width: 0; } }\n        .card-sel {')
    start = text.index('    private Div BuildCards')
    end = text.index('    protected override Node Build()', start)
    cards = (HERE / 'Cards.cs.in').read_text(encoding='utf-8')
    with output.open('x', encoding='utf-8') as target:
        target.write(text[:start] + cards + '\n' + text[end:])


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('source', type=Path)
    parser.add_argument('output', type=Path)
    args = parser.parse_args()
    prepare(args.source, args.output)
