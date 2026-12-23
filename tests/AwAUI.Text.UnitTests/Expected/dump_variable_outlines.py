"""
生成 AwATest-variable-outlines.txt：CFF2 可变字体在若干轴取值下的逐字形精确边界（fontTools 插值，y 向上，含曲线极值）。
每行：字体 wght wdth 字形号 xMin yMin xMax yMax（wdth 为 0 表示字体没有该轴）。

  /tmp/ft/bin/python -I dump_variable_outlines.py ../../TestFiles/Fonts
"""
import os, sys
from fontTools.ttLib import TTFont
from fontTools.pens.boundsPen import BoundsPen

FONTS = sys.argv[1] if len(sys.argv) > 1 else '../../TestFiles/Fonts'
lines = []
for name in ('AwATest-Cff2.otf', 'AwATest-VarCff2.otf'):
    font = TTFont(os.path.join(FONTS, name))
    axes = [a.axisTag for a in font['fvar'].axes]
    for wght, wdth in ((100, 100), (250, 100), (400, 100), (650, 100), (775, 110), (900, 100), (900, 125)):
        location = {'wght': wght}
        if 'wdth' in axes:
            location['wdth'] = wdth
        elif wdth != 100:
            continue
        glyphs = font.getGlyphSet(location=location)
        for gid, glyph in enumerate(font.getGlyphOrder()):
            pen = BoundsPen(glyphs)
            glyphs[glyph].draw(pen)
            if pen.bounds:
                values = ' '.join('%.2f' % v for v in pen.bounds)
                lines.append('%s %d %d %d %s' % (name, wght, wdth if 'wdth' in axes else 0, gid, values))
with open('AwATest-variable-outlines.txt', 'w') as f:
    f.write('\n'.join(lines) + '\n')
