using System;
using System.Collections.Generic;
using System.Text;

namespace AwAUI.Markup.Compiler.Styles;

/// <summary>
/// 安全的 CSS 压缩器：去掉无意义的空白、换行、缩进、普通注释与块尾多余的分号，保留语义相关的空白
/// （后代选择器、<c>calc()</c> 运算符两侧、<c>@media ... and (...)</c>、字符串、未加引号的 <c>url()</c>、
/// 十六进制转义后的单个空白、空白自定义属性值 <c>--x: ;</c> 与 <c>var(--x, )</c>）以及许可证注释（<c>/*! ... */</c>）。
/// <para>
/// 实现为单遍扫描 + 显式块栈：任意输入（含损坏的 CSS）线性时间、不递归、不抛异常；
/// 完整的语法校验与诊断仍由运行时的 <c>AwAUI.Css</c> 负责。
/// </para>
/// </summary>
public static class CssMinifier
{
    /// <summary>压缩 <paramref name="css"/>。输入为空或仅空白时返回空串。</summary>
    public static string Minify(string css)
    {
        if (css is null) throw new ArgumentNullException(nameof(css));
        if (css.Length == 0) return string.Empty;
        return new Minifier(css).Run();
    }

    enum Block : byte
    {
        /// <summary>规则列表：顶层、条件组规则或 <c>@keyframes</c> 内。</summary>
        Rules,
        /// <summary>声明列表：样式规则或声明式 at 规则（<c>@font-face</c>、<c>@property</c> 等）内，可含嵌套规则。</summary>
        Declarations,
    }

    struct Frame
    {
        public Block Kind;
        public bool PendingSemicolon;

        public Frame(Block kind)
        {
            Kind = kind;
            PendingSemicolon = false;
        }
    }

    sealed class Minifier
    {
        readonly string _s;
        readonly StringBuilder _out;
        readonly List<Frame> _stack = new();
        int _pos;

        public Minifier(string s)
        {
            _s = s;
            _out = new StringBuilder(s.Length);
        }

        Block Current => _stack.Count == 0 ? Block.Rules : _stack[_stack.Count - 1].Kind;

        bool PendingSemicolon
        {
            get => _stack.Count > 0 && _stack[_stack.Count - 1].PendingSemicolon;
            set
            {
                if (_stack.Count > 0)
                {
                    var top = _stack[_stack.Count - 1];
                    top.PendingSemicolon = value;
                    _stack[_stack.Count - 1] = top;
                }
            }
        }

        void FlushSemicolon()
        {
            if (PendingSemicolon)
            {
                _out.Append(';');
                PendingSemicolon = false;
            }
        }

        public string Run()
        {
            while (true)
            {
                SkipTrivia();
                if (_pos >= _s.Length) break;
                char c = _s[_pos];
                if (c == '}')
                {
                    // 块尾的声明不需要分号
                    if (_stack.Count > 0) _stack.RemoveAt(_stack.Count - 1);
                    _out.Append('}');
                    _pos++;
                    continue;
                }
                if (c == ';')
                {
                    _pos++;
                    continue;
                }
                if (c == '@')
                {
                    FlushSemicolon();
                    AtRule();
                    continue;
                }
                if (Current == Block.Rules) QualifiedRule();
                else DeclarationOrNestedRule();
            }
            return _out.ToString();
        }

        void AtRule()
        {
            int atStart = _pos;
            int nameStart = _pos + 1;
            int i = nameStart;
            while (i < _s.Length && IsNameChar(_s[i])) i++;
            string rawName = _s.Substring(nameStart, i - nameStart);
            string name = rawName.ToLowerInvariant();
            if (name.StartsWith("-", StringComparison.Ordinal))
            {
                int dash = name.IndexOf('-', 1);
                if (dash > 0) name = name.Substring(dash + 1);
            }

            int end = ScanPrelude(i, out char stop);
            _out.Append(_s, atStart, i - atStart);

            // 记下当前输出长度，判断 prelude 压缩后是否非空，非空时在 @name 后补一个空格
            int beforePrelude = _out.Length;
            _out.Append(' ');
            EmitValue(i, end, isAtRulePrelude: true);
            if (_out.Length == beforePrelude + 1) _out.Length = beforePrelude;

            _pos = end;
            if (stop != '{')
            {
                if (stop == ';')
                {
                    _out.Append(';');
                    _pos++;
                }
                return;
            }

            _out.Append('{');
            _pos++; // {
            switch (name)
            {
                case "media":
                case "supports":
                case "layer":
                case "container":
                case "scope":
                case "starting-style":
                case "document":
                    _stack.Add(new Frame(Current == Block.Declarations ? Block.Declarations : Block.Rules));
                    break;
                case "keyframes":
                    _stack.Add(new Frame(Block.Rules));
                    break;
                case "font-face":
                case "property":
                case "page":
                case "counter-style":
                case "font-palette-values":
                case "position-try":
                    _stack.Add(new Frame(Block.Declarations));
                    break;
                default:
                    _stack.Add(new Frame(Current == Block.Declarations ? Block.Declarations : Block.Rules));
                    break;
            }
        }

        void QualifiedRule()
        {
            int start = _pos;
            int end = ScanPrelude(start, out char stop);
            if (stop == '{')
            {
                EmitSelector(start, end);
                _out.Append('{');
                _pos = end + 1;
                _stack.Add(new Frame(Block.Declarations));
                return;
            }

            // 没有块的语法（损坏输入或顶层语句）：保留内容
            EmitValue(start, end, isAtRulePrelude: false);
            if (stop == ';')
            {
                _out.Append(';');
                _pos = end + 1;
            }
            else
            {
                _pos = end;
            }
        }

        void DeclarationOrNestedRule()
        {
            int start = _pos;
            bool custom = _pos + 1 < _s.Length && _s[_pos] == '-' && _s[_pos + 1] == '-';
            if (custom)
            {
                FlushSemicolon();
                int end = ScanCustomDeclarationValue(start, out bool hadSemicolon);
                EmitDeclaration(start, end, isCustomProperty: true);
                PendingSemicolon = true;
                _pos = hadSemicolon ? end + 1 : end;
                return;
            }

            int preludeEnd = ScanPrelude(start, out char stop);
            if (stop == '{')
            {
                FlushSemicolon();
                EmitSelector(start, preludeEnd);
                _out.Append('{');
                _pos = preludeEnd + 1;
                _stack.Add(new Frame(Block.Declarations));
                return;
            }

            FlushSemicolon();
            EmitDeclaration(start, preludeEnd, isCustomProperty: false);
            PendingSemicolon = true;
            _pos = stop == ';' ? preludeEnd + 1 : preludeEnd;
        }

        // ------------------------------------------------------------ 扫描辅助

        int ScanPrelude(int from, out char stop)
        {
            int depth = 0;
            int i = from;
            while (i < _s.Length)
            {
                int skipped = SkipAtom(i);
                if (skipped != i)
                {
                    i = skipped;
                    continue;
                }
                char c = _s[i];
                if (c == '(' || c == '[') depth++;
                else if ((c == ')' || c == ']') && depth > 0) depth--;
                else if (depth == 0 && (c == '{' || c == ';' || c == '}'))
                {
                    stop = c;
                    return i;
                }
                i++;
            }
            stop = '\0';
            return i;
        }

        /// <summary>扫描自定义属性声明直到顶层 <c>;</c> 或不配对的 <c>}</c>（返回不含终止符的结束位置）。</summary>
        int ScanCustomDeclarationValue(int from, out bool hadSemicolon)
        {
            int depth = 0;
            int i = from;
            while (i < _s.Length)
            {
                int skipped = SkipAtom(i);
                if (skipped != i)
                {
                    i = skipped;
                    continue;
                }
                char c = _s[i];
                if (c == '(' || c == '[' || c == '{') depth++;
                else if (c == '}')
                {
                    if (depth == 0)
                    {
                        hadSemicolon = false;
                        return i;
                    }
                    depth--;
                }
                else if (c == ')' || c == ']')
                {
                    if (depth > 0) depth--;
                }
                else if (c == ';' && depth == 0)
                {
                    hadSemicolon = true;
                    return i;
                }
                i++;
            }
            hadSemicolon = false;
            return i;
        }

        void SkipTrivia()
        {
            while (_pos < _s.Length)
            {
                char c = _s[_pos];
                if (IsWhitespace(c))
                {
                    _pos++;
                }
                else if (c == '/' && _pos + 1 < _s.Length && _s[_pos + 1] == '*')
                {
                    int end = SkipComment(_pos);
                    if (IsLicenseComment(_pos, end)) _out.Append(_s, _pos, end - _pos);
                    _pos = end;
                }
                else if (c == '<' && _stack.Count == 0 && string.CompareOrdinal(_s, _pos, "<!--", 0, 4) == 0)
                {
                    _pos += 4;
                }
                else if (c == '-' && _stack.Count == 0 && string.CompareOrdinal(_s, _pos, "-->", 0, 3) == 0)
                {
                    _pos += 3;
                }
                else
                {
                    break;
                }
            }
        }

        int SkipAtom(int i)
        {
            char c = _s[i];
            if (c == '/' && i + 1 < _s.Length && _s[i + 1] == '*') return SkipComment(i);
            if (c == '"' || c == '\'') return SkipString(i, _s.Length);
            if (c == '\\') return SkipEscape(i, _s.Length);
            if ((c == 'u' || c == 'U') && IsUrlStart(i, _s.Length, i > 0 ? _s[i - 1] : '\0')) return SkipUrl(i, _s.Length);
            return i;
        }

        int SkipComment(int i)
        {
            int end = _s.IndexOf("*/", i + 2, StringComparison.Ordinal);
            return end < 0 ? _s.Length : end + 2;
        }

        bool IsLicenseComment(int start, int end) =>
            end - start >= 5 && _s[start] == '/' && _s[start + 1] == '*' && _s[start + 2] == '!';

        int SkipString(int i, int limit)
        {
            char quote = _s[i];
            int j = i + 1;
            while (j < limit)
            {
                char d = _s[j];
                if (d == quote) return j + 1;
                if (d == '\\')
                {
                    if (j + 2 < limit && _s[j + 1] == '\r' && _s[j + 2] == '\n') j += 3;
                    else j = Math.Min(j + 2, limit);
                }
                else if (d == '\n' || d == '\r' || d == '\f') return j;
                else j++;
            }
            return limit;
        }

        /// <summary>CSS 转义（CSS Syntax §4.3.7）：十六进制转义后的单个空白是转义记号的一部分，不能吞掉。</summary>
        int SkipEscape(int i, int limit)
        {
            if (i + 1 >= limit) return limit;
            int j = i + 1;
            int hex = 0;
            while (j < limit && hex < 6 && IsHex(_s[j]))
            {
                j++;
                hex++;
            }
            if (hex > 0)
            {
                if (j < limit && IsWhitespace(_s[j]))
                {
                    if (_s[j] == '\r' && j + 1 < limit && _s[j + 1] == '\n') j += 2;
                    else j++;
                }
                return j;
            }
            if (_s[j] == '\r' && j + 1 < limit && _s[j + 1] == '\n') return j + 2;
            return j + 1;
        }

        void AppendEscape(int start, int end)
        {
            // 十六进制转义尾随的换行/制表符规范化为单个空格
            if (end - start >= 3 && IsHex(_s[start + 1]) && IsWhitespace(_s[end - 1]))
            {
                int trim = end - 1;
                if (trim > start + 1 && _s[trim] == '\n' && _s[trim - 1] == '\r') trim--;
                _out.Append(_s, start, trim - start);
                _out.Append(' ');
                return;
            }
            _out.Append(_s, start, end - start);
        }

        bool IsUrlStart(int i, int limit, char prev)
        {
            if (i + 4 > limit) return false;
            if (prev != '\0' && IsNameChar(prev)) return false;
            return (_s[i] == 'u' || _s[i] == 'U')
                && (_s[i + 1] == 'r' || _s[i + 1] == 'R')
                && (_s[i + 2] == 'l' || _s[i + 2] == 'L')
                && _s[i + 3] == '(';
        }

        int SkipUrl(int i, int limit)
        {
            int j = i + 4;
            while (j < limit && IsWhitespace(_s[j])) j++;
            if (j < limit && (_s[j] == '"' || _s[j] == '\''))
            {
                j = SkipString(j, limit);
                while (j < limit && IsWhitespace(_s[j])) j++;
                return j < limit && _s[j] == ')' ? j + 1 : j;
            }
            while (j < limit)
            {
                char c = _s[j];
                if (c == ')') return j + 1;
                if (c == '\\') j = SkipEscape(j, limit);
                else j++;
            }
            return limit;
        }

        int EmitUrl(int i, int limit)
        {
            _out.Append(_s, i, 4); // url(
            int j = i + 4;
            while (j < limit && IsWhitespace(_s[j])) j++;
            if (j < limit && (_s[j] == '"' || _s[j] == '\''))
            {
                int strEnd = SkipString(j, limit);
                _out.Append(_s, j, strEnd - j);
                j = strEnd;
                while (j < limit && IsWhitespace(_s[j])) j++;
                if (j < limit && _s[j] == ')')
                {
                    _out.Append(')');
                    return j + 1;
                }
                return j;
            }
            int urlStart = j;
            int urlLastNonWs = j;
            while (j < limit)
            {
                char c = _s[j];
                if (c == ')')
                {
                    _out.Append(_s, urlStart, urlLastNonWs - urlStart);
                    _out.Append(')');
                    return j + 1;
                }
                if (c == '\\')
                {
                    j = SkipEscape(j, limit);
                    urlLastNonWs = j;
                }
                else
                {
                    j++;
                    if (!IsWhitespace(c)) urlLastNonWs = j;
                }
            }
            _out.Append(_s, urlStart, urlLastNonWs - urlStart);
            return limit;
        }

        // ------------------------------------------------------------ 选择器压缩

        void EmitSelector(int start, int end)
        {
            int parenDepth = 0;
            int bracketDepth = 0;
            bool pendingSpace = false;
            char lastSig = '\0';
            bool lastWasCombinator = false;
            int i = start;

            while (i < end)
            {
                char c = _s[i];
                if (IsWhitespace(c))
                {
                    pendingSpace = true;
                    i++;
                    continue;
                }
                if (c == '/' && i + 1 < end && _s[i + 1] == '*')
                {
                    int cEnd = Math.Min(SkipComment(i), end);
                    if (IsLicenseComment(i, cEnd))
                    {
                        _out.Append(_s, i, cEnd - i);
                    }
                    else if (lastSig != '\0' && NeedsSpaceAcrossComment(lastSig, cEnd, end))
                    {
                        pendingSpace = true;
                    }
                    i = cEnd;
                    continue;
                }
                if (c == '"' || c == '\'')
                {
                    int sEnd = SkipString(i, end);
                    if (pendingSpace && ShouldEmitSelectorSpace(lastSig, lastWasCombinator)) _out.Append(' ');
                    pendingSpace = false;
                    _out.Append(_s, i, sEnd - i);
                    lastSig = c;
                    lastWasCombinator = false;
                    i = sEnd;
                    continue;
                }
                if (c == '\\')
                {
                    int eEnd = SkipEscape(i, end);
                    if (pendingSpace && ShouldEmitSelectorSpace(lastSig, lastWasCombinator)) _out.Append(' ');
                    pendingSpace = false;
                    AppendEscape(i, eEnd);
                    lastSig = 'a';
                    lastWasCombinator = false;
                    i = eEnd;
                    continue;
                }
                if (c == '(' || c == '[')
                {
                    if (pendingSpace && ShouldEmitSelectorSpace(lastSig, lastWasCombinator)) _out.Append(' ');
                    pendingSpace = false;
                    _out.Append(c);
                    if (c == '(') parenDepth++;
                    else bracketDepth++;
                    lastSig = c;
                    lastWasCombinator = false;
                    i++;
                    continue;
                }
                if (c == ')' || c == ']')
                {
                    pendingSpace = false;
                    _out.Append(c);
                    if (c == ')' && parenDepth > 0) parenDepth--;
                    else if (c == ']' && bracketDepth > 0) bracketDepth--;
                    lastSig = c;
                    lastWasCombinator = false;
                    i++;
                    continue;
                }
                if (c == ',')
                {
                    pendingSpace = false;
                    _out.Append(',');
                    lastSig = ',';
                    lastWasCombinator = false;
                    i++;
                    continue;
                }
                if (parenDepth == 0 && bracketDepth == 0)
                {
                    if (c == '>' || c == '+' || c == '~')
                    {
                        pendingSpace = false;
                        _out.Append(c);
                        lastSig = c;
                        lastWasCombinator = true;
                        i++;
                        continue;
                    }
                    if (c == '|' && i + 1 < end && _s[i + 1] == '|')
                    {
                        pendingSpace = false;
                        _out.Append("||");
                        lastSig = '|';
                        lastWasCombinator = true;
                        i += 2;
                        continue;
                    }
                }

                if (pendingSpace && ShouldEmitSelectorSpace(lastSig, lastWasCombinator)) _out.Append(' ');
                pendingSpace = false;
                _out.Append(c);
                lastSig = c;
                lastWasCombinator = false;
                i++;
            }
        }

        static bool ShouldEmitSelectorSpace(char lastSig, bool lastWasCombinator) =>
            lastSig != '\0' && lastSig != ',' && lastSig != '(' && lastSig != '[' && !lastWasCombinator;

        // ------------------------------------------------------------ 声明与值压缩

        void EmitDeclaration(int start, int end, bool isCustomProperty)
        {
            int colon = FindTopLevelColon(start, end);
            if (colon < 0)
            {
                EmitValue(start, end, isAtRulePrelude: false);
                return;
            }

            EmitPropertyName(start, colon);
            _out.Append(':');

            if (isCustomProperty && IsWhitespaceOrCommentsOnly(colon + 1, end, out bool hasWhitespace))
            {
                // CSS Variables 规范：--foo: ;（单个空白记号）与 --foo:; 语义不同，保留单个空格
                if (hasWhitespace) _out.Append(' ');
                return;
            }

            EmitValue(colon + 1, end, isAtRulePrelude: false);
        }

        int FindTopLevelColon(int start, int end)
        {
            int depth = 0;
            int i = start;
            while (i < end)
            {
                int skipped = SkipAtom(i);
                if (skipped != i)
                {
                    i = Math.Min(skipped, end);
                    continue;
                }
                char c = _s[i];
                if (c == '(' || c == '[' || c == '{') depth++;
                else if ((c == ')' || c == ']' || c == '}') && depth > 0) depth--;
                else if (c == ':' && depth == 0) return i;
                i++;
            }
            return -1;
        }

        void EmitPropertyName(int start, int end)
        {
            int i = start;
            while (i < end)
            {
                char c = _s[i];
                if (IsWhitespace(c))
                {
                    i++;
                    continue;
                }
                if (c == '/' && i + 1 < end && _s[i + 1] == '*')
                {
                    i = Math.Min(SkipComment(i), end);
                    continue;
                }
                if (c == '\\')
                {
                    int eEnd = SkipEscape(i, end);
                    AppendEscape(i, eEnd);
                    i = eEnd;
                    continue;
                }
                _out.Append(c);
                i++;
            }
        }

        bool IsWhitespaceOrCommentsOnly(int start, int end, out bool hasWhitespace)
        {
            hasWhitespace = false;
            int i = start;
            while (i < end)
            {
                char c = _s[i];
                if (IsWhitespace(c))
                {
                    hasWhitespace = true;
                    i++;
                }
                else if (c == '/' && i + 1 < end && _s[i + 1] == '*')
                {
                    i = Math.Min(SkipComment(i), end);
                }
                else
                {
                    return false;
                }
            }
            return true;
        }

        void EmitValue(int start, int end, bool isAtRulePrelude)
        {
            int parenDepth = 0;
            bool pendingSpace = false;
            char lastSig = '\0';
            int i = start;

            while (i < end)
            {
                char c = _s[i];
                if (IsWhitespace(c))
                {
                    pendingSpace = true;
                    i++;
                    continue;
                }
                if (c == '/' && i + 1 < end && _s[i + 1] == '*')
                {
                    int cEnd = Math.Min(SkipComment(i), end);
                    if (IsLicenseComment(i, cEnd))
                    {
                        _out.Append(_s, i, cEnd - i);
                    }
                    else if (lastSig != '\0' && NeedsSpaceAcrossComment(lastSig, cEnd, end))
                    {
                        pendingSpace = true;
                    }
                    i = cEnd;
                    continue;
                }
                if ((c == 'u' || c == 'U') && IsUrlStart(i, end, i > start ? _s[i - 1] : '\0'))
                {
                    if (pendingSpace && ShouldEmitValueSpace(lastSig, isAtRulePrelude, parenDepth)) _out.Append(' ');
                    pendingSpace = false;
                    i = EmitUrl(i, end);
                    lastSig = ')';
                    continue;
                }
                if (c == '"' || c == '\'')
                {
                    int sEnd = SkipString(i, end);
                    if (pendingSpace && ShouldEmitValueSpace(lastSig, isAtRulePrelude, parenDepth)) _out.Append(' ');
                    pendingSpace = false;
                    _out.Append(_s, i, sEnd - i);
                    lastSig = c;
                    i = sEnd;
                    continue;
                }
                if (c == '\\')
                {
                    int eEnd = SkipEscape(i, end);
                    if (pendingSpace && ShouldEmitValueSpace(lastSig, isAtRulePrelude, parenDepth)) _out.Append(' ');
                    pendingSpace = false;
                    AppendEscape(i, eEnd);
                    lastSig = 'a';
                    i = eEnd;
                    continue;
                }
                if (c == '(')
                {
                    // 保留 `and (`、`not (`、`@media (` 括号前的空格；去掉 `((`、`, (`、`[ (` 后的空格
                    if (pendingSpace && ShouldEmitValueSpace(lastSig, isAtRulePrelude, parenDepth)) _out.Append(' ');
                    pendingSpace = false;
                    _out.Append('(');
                    parenDepth++;
                    lastSig = '(';
                    i++;
                    continue;
                }
                if (c == ')')
                {
                    // 保留 var(--x, ) 逗号与右括号之间的单个空白回退值
                    if (pendingSpace && lastSig == ',') _out.Append(' ');
                    pendingSpace = false;
                    _out.Append(')');
                    if (parenDepth > 0) parenDepth--;
                    lastSig = ')';
                    i++;
                    continue;
                }
                if (c == ',')
                {
                    pendingSpace = false;
                    _out.Append(',');
                    lastSig = ',';
                    i++;
                    continue;
                }
                if (c == ':' && isAtRulePrelude && parenDepth > 0)
                {
                    // @media (min-width: 600px) → @media (min-width:600px)
                    pendingSpace = false;
                    _out.Append(':');
                    lastSig = ':';
                    i++;
                    continue;
                }
                if (c == '!' && !isAtRulePrelude && TryMatchTrailingImportant(i, end))
                {
                    pendingSpace = false;
                    _out.Append("!important");
                    return;
                }

                if (pendingSpace && ShouldEmitValueSpace(lastSig, isAtRulePrelude, parenDepth)) _out.Append(' ');
                pendingSpace = false;
                _out.Append(c);
                lastSig = c;
                i++;
            }
        }

        static bool ShouldEmitValueSpace(char lastSig, bool isAtRulePrelude, int parenDepth) =>
            lastSig != '\0'
            && lastSig != '('
            && lastSig != '['
            && lastSig != ','
            && !(isAtRulePrelude && parenDepth > 0 && lastSig == ':');

        bool TryMatchTrailingImportant(int bangPos, int end)
        {
            int j = bangPos + 1;
            while (j < end)
            {
                if (IsWhitespace(_s[j])) j++;
                else if (_s[j] == '/' && j + 1 < end && _s[j + 1] == '*') j = Math.Min(SkipComment(j), end);
                else break;
            }
            if (j + 9 > end) return false;
            if (string.Compare(_s, j, "important", 0, 9, StringComparison.OrdinalIgnoreCase) != 0) return false;
            j += 9;
            while (j < end)
            {
                if (IsWhitespace(_s[j])) j++;
                else if (_s[j] == '/' && j + 1 < end && _s[j + 1] == '*') j = Math.Min(SkipComment(j), end);
                else return false;
            }
            return true;
        }

        /// <summary>去掉普通注释后，两侧字符直接拼在一起是否可能合并成同一个记号或意外构成注释起点。</summary>
        bool NeedsSpaceAcrossComment(char prev, int afterComment, int end)
        {
            if (afterComment >= end) return false;
            char next = _s[afterComment];
            if (IsWhitespace(next)) return false;
            if (prev == '/' && next == '*') return true;
            if (IsNameChar(prev) && (IsNameChar(next) || next == '\\')) return true;
            if (char.IsDigit(prev) && next == '.') return true;
            return false;
        }

        static bool IsWhitespace(char c) => c == ' ' || c == '\t' || c == '\n' || c == '\r' || c == '\f';

        static bool IsNameChar(char c) => c == '-' || c == '_' || char.IsLetterOrDigit(c) || c > 0x7F;

        static bool IsHex(char c) => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
    }
}
