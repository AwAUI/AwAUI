"""
生成 AwATest-Var.ttf（glyf + gvar）与 AwATest-VarCff2.otf（CFF2）：本仓库自制的可变字体（CC0，见 README.md）。
母版由 FontBuilder 生成简单几何形状，再由 fontTools varLib 合并，因此变化表（gvar、HVAR、CFF2 blend 等）
来自独立实现，可与 HarfBuzz 交叉核对。

  /tmp/ft/bin/python -I build_variable_fonts.py <输出目录>
"""
import os, sys
from fontTools import varLib
from fontTools.designspaceLib import DesignSpaceDocument, AxisDescriptor, SourceDescriptor, RuleDescriptor
from fontTools.feaLib.builder import addOpenTypeFeaturesFromString
from fontTools.fontBuilder import FontBuilder
from fontTools.pens.t2CharStringPen import T2CharStringPen
from fontTools.pens.ttGlyphPen import TTGlyphPen
from fontTools.ttLib.tables import otTables as ot

OUT = sys.argv[1] if len(sys.argv) > 1 else '.'
ORDER = ['.notdef', 'space', 'A', 'B', 'C', 'D', 'D.heavy']
CMAP = {0x20: 'space', 0x41: 'A', 0x42: 'B', 0x43: 'C', 0x44: 'D'}


def master(cff, wght, wdth):
    w = (wght - 400) / 500.0        # -0.6 .. 1
    d = (wdth - 100) / 25.0         # -1 .. 1
    widths = {'.notdef': 500, 'space': 250, 'A': 600, 'B': 640, 'C': 560, 'D': 580, 'D.heavy': 700}
    advances = {g: round(a + 120 * w + 100 * d + (40 * w * d if g == 'A' else 0)) for g, a in widths.items()}
    fb = FontBuilder(1000, isTTF=not cff)
    fb.setupGlyphOrder(ORDER)
    fb.setupCharacterMap(CMAP)
    glyphs = {}
    for name in ORDER:
        pen = T2CharStringPen(advances[name], None) if cff else TTGlyphPen(None)
        if name != 'space':
            right = advances[name] - 50
            top = 700 if name != 'C' else 500
            stem = round(100 + 60 * w)
            # A 的中间母版不在直线上，产生中间区域
            bump = 30 if name == 'A' and wght == 650 else 0
            pen.moveTo((50, 0))
            pen.lineTo((50, top + bump))
            if cff:
                pen.curveTo((50 + stem, top + 20), (right - stem, top + 20), (right, top))
            else:
                pen.qCurveTo((50 + stem, top + 20), (right, top))
            pen.lineTo((right, 0))
            pen.closePath()
        glyphs[name] = pen.getCharString() if cff else pen.glyph()
    if cff:
        fb.setupCFF('AwATestVar', {}, glyphs, {})
    else:
        fb.setupGlyf(glyphs)
    lsb = 0 if cff else None
    fb.setupHorizontalMetrics({g: (advances[g], 0 if g == 'space' else 50) for g in ORDER})
    fb.setupHorizontalHeader(ascent=800, descent=-200)
    fb.setupNameTable({'familyName': 'AwATest Var', 'styleName': 'Regular'})
    fb.setupOS2(sTypoAscender=round(800 + 50 * w), sTypoDescender=round(-200 - 20 * w), sTypoLineGap=round(90 + 10 * w),
                usWinAscent=round(900 + 60 * w), usWinDescent=round(250 + 30 * w),
                sxHeight=round(500 + 20 * w), sCapHeight=round(700 + 10 * w),
                yStrikeoutPosition=round(300 + 15 * w), yStrikeoutSize=round(50 + 25 * w), version=4)
    fb.setupPost(underlinePosition=round(-100 - 20 * w), underlineThickness=round(50 + 30 * w))
    return fb.font


def add_kerning_variations(font):
    """GPOS FeatureVariations：默认 C A 收紧 50；设计字重 ≥ 650 时 'kern' 换成收紧 200 的查找。"""
    addOpenTypeFeaturesFromString(font, 'lookup heavy { pos C A -200; } heavy; feature kern { pos C A -50; } kern;', tables=['GPOS'])
    gpos = font['GPOS'].table
    # feaLib 按定义顺序编号：查找 0 = heavy（没有特性引用），查找 1 = 默认 kern
    condition = ot.ConditionTable()
    condition.Format, condition.AxisIndex = 1, 0
    condition.FilterRangeMinValue, condition.FilterRangeMaxValue = 0.5, 1.0
    record = ot.FeatureVariationRecord()
    record.ConditionSet = ot.ConditionSet()
    record.ConditionSet.ConditionTable = [condition]
    feature = ot.Feature()
    feature.FeatureParams, feature.LookupListIndex = None, [0]
    substitution = ot.FeatureTableSubstitutionRecord()
    substitution.FeatureIndex, substitution.Feature = 0, feature
    record.FeatureTableSubstitution = ot.FeatureTableSubstitution()
    record.FeatureTableSubstitution.Version = 0x00010000
    record.FeatureTableSubstitution.SubstitutionRecord = [substitution]
    gpos.FeatureVariations = ot.FeatureVariations()
    gpos.FeatureVariations.Version = 0x00010000
    gpos.FeatureVariations.FeatureVariationRecord = [record]
    gpos.Version = 0x00010001


def build(cff):
    ds = DesignSpaceDocument()
    for tag, name, lo, default, hi in (('wght', 'Weight', 100, 400, 900), ('wdth', 'Width', 75, 100, 125)):
        axis = AxisDescriptor(tag=tag, name=name, minimum=lo, default=default, maximum=hi)
        if tag == 'wght':
            axis.map = [(100, 100), (400, 400), (650, 700), (900, 900)]   # avar：用户值 → 设计值
        ds.addAxis(axis)
    locations = [(400, 100), (100, 100), (900, 100), (400, 75), (400, 125), (900, 125), (650, 100)]
    for wght, wdth in locations:
        source = SourceDescriptor()
        source.font = master(cff, wght, wdth)
        source.location = {'Weight': wght, 'Width': wdth}
        ds.addSource(source)
    # GSUB FeatureVariations（rvrn）：设计字重 ≥ 650 时 D → D.heavy
    ds.addRule(RuleDescriptor(name='heavy', conditionSets=[[{'name': 'Weight', 'minimum': 650, 'maximum': 900}]],
                              subs=[('D', 'D.heavy')]))
    font = varLib.build(ds)[0]
    add_kerning_variations(font)
    font['head'].created = font['head'].modified = 0
    font.recalcTimestamp = False
    return font


build(False).save(os.path.join(OUT, 'AwATest-Var.ttf'))
build(True).save(os.path.join(OUT, 'AwATest-VarCff2.otf'))
