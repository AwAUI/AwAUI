using System;
using AwAUI.Css;
using AwAUI.Graphics;
using AwAUI.Text;

namespace AwAUI.UI;

public sealed partial class DrawingSurfaceElement
{
    // 只缓存不可变命令，不缓存设备像素。旧帧可以继续读取被替换的列表。
    sealed class TileCache
    {
        const int MaxAxis = 64;
        public Action<DrawingSurfacePaintContext, Rect> Draw = null!;
        public int Size;
        readonly DrawingContext _recorder = new();
        DisplayList?[] _cells = [];
        int _columns, _rows, _step;
        Rect _box;
        ComputedStyle? _style;
        TextEngine? _engine;
        float _scale;

        public void InvalidateAll() => Array.Clear(_cells);

        public bool Invalidate(Rect damage)
        {
            if (_cells.Length == 0) return true;
            var clipped = _box.Intersect(damage);
            if (clipped.IsEmpty) return false;
            int left = Math.Clamp((int)MathF.Floor((clipped.Left - _box.Left) / _step), 0, _columns - 1);
            int right = Math.Clamp((int)MathF.Ceiling((clipped.Right - _box.Left) / _step), left + 1, _columns);
            int top = Math.Clamp((int)MathF.Floor((clipped.Top - _box.Top) / _step), 0, _rows - 1);
            int bottom = Math.Clamp((int)MathF.Ceiling((clipped.Bottom - _box.Top) / _step), top + 1, _rows);
            for (int y = top; y < bottom; y++) Array.Clear(_cells, y * _columns + left, right - left);
            return true;
        }

        public void Paint(in DrawingSurfacePaintContext context)
        {
            var box = context.ContentBox;
            int step = Math.Max(Size, (int)MathF.Ceiling(MathF.Max(box.Width, box.Height) / MaxAxis));
            if (_step != step || _box != box || _scale != context.Scale || !ReferenceEquals(_style, context.Style)
                || !ReferenceEquals(_engine, context.TextEngine))
            {
                _box = box;
                _scale = context.Scale;
                _style = context.Style;
                _engine = context.TextEngine;
                _step = step;
                _columns = Math.Clamp((int)MathF.Ceiling(box.Width / step), 1, MaxAxis);
                _rows = Math.Clamp((int)MathF.Ceiling(box.Height / step), 1, MaxAxis);
                int count = _columns * _rows;
                if (_cells.Length != count) _cells = new DisplayList?[count];
                else InvalidateAll();
            }
            for (int row = 0; row < _rows; row++)
            for (int column = 0; column < _columns; column++)
            {
                ref var cell = ref _cells[row * _columns + column];
                cell ??= Record(column, row, in context);
                context.DrawingContext.DrawDisplayList(cell);
            }
        }

        DisplayList Record(int x, int y, in DrawingSurfacePaintContext context)
        {
            float left = _box.X + x * (float)_step, top = _box.Y + y * (float)_step;
            float right = x == _columns - 1 ? _box.Right : _box.X + (x + 1) * (float)_step;
            float bottom = y == _rows - 1 ? _box.Bottom : _box.Y + (y + 1) * (float)_step;
            var tile = Rect.FromLTRB(left, top, right, bottom);
            _recorder.Reset();
            try
            {
                // 相邻块的分割线采用硬裁剪，避免在共享边缘重复叠加部分覆盖率。
                _recorder.ClipRect(tile, antiAlias: false);
                Draw(new DrawingSurfacePaintContext(_recorder, _box, context.TextEngine, context.Style, _scale), tile);
                return _recorder.FinishKeepingBuffer(65536);
            }
            finally
            {
                _recorder.ResetForPool(65536);
            }
        }
    }
}
