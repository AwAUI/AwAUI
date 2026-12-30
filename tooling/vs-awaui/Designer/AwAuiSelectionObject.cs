using System;
using System.Collections.Generic;
using System.ComponentModel;

namespace AwAUI.VisualStudio.Designer
{
    public sealed class AwAuiLivePropItem
    {
        public string Name { get; set; } = string.Empty;
        public string TypeName { get; set; } = "String";
        public string CurrentValue { get; set; } = string.Empty;
    }

    public sealed class AwAuiInspectSnapshot
    {
        public bool Found { get; set; }
        public string Tag { get; set; } = string.Empty;
        public string Id { get; set; } = string.Empty;
        public string Classes { get; set; } = string.Empty;
        public string ComponentName { get; set; } = string.Empty;
        public string SourcePath { get; set; } = string.Empty;
        public int? SourceLine { get; set; }
        public int? SourceColumn { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        public string Display { get; set; } = string.Empty;
        public string Background { get; set; } = string.Empty;
        public double MarginTop { get; set; }
        public double MarginRight { get; set; }
        public double MarginBottom { get; set; }
        public double MarginLeft { get; set; }
        public double PaddingTop { get; set; }
        public double PaddingRight { get; set; }
        public double PaddingBottom { get; set; }
        public double PaddingLeft { get; set; }
        public string TextPreview { get; set; } = string.Empty;
    }

    /// <summary>
    /// Exposes the selected AwAUI element and component Live Props to Visual Studio's native
    /// Properties Window (<c>F4</c>) via <see cref="ICustomTypeDescriptor"/>, mirroring WPF XAML Designer.
    /// </summary>
    public sealed class AwAuiSelectionObject : CustomTypeDescriptor
    {
        readonly AwAuiInspectSnapshot? _inspect;
        readonly IReadOnlyList<AwAuiLivePropItem> _liveProps;
        readonly Action<string, string> _onSetProp;

        public AwAuiSelectionObject(
            AwAuiInspectSnapshot? inspect,
            IReadOnlyList<AwAuiLivePropItem> liveProps,
            Action<string, string> onSetProp)
        {
            _inspect = inspect;
            _liveProps = liveProps;
            _onSetProp = onSetProp;
        }

        public override string GetClassName() => _inspect?.ComponentName ?? "AwAUI Component";

        public override string GetComponentName() =>
            _inspect is { Found: true }
                ? (!string.IsNullOrEmpty(_inspect.Id) ? $"<{_inspect.Tag}#{_inspect.Id}>" : $"<{_inspect.Tag}>")
                : "Root";

        public override PropertyDescriptorCollection GetProperties() => GetProperties(null);

        public override PropertyDescriptorCollection GetProperties(Attribute[]? attributes)
        {
            var list = new List<PropertyDescriptor>();

            foreach (AwAuiLivePropItem prop in _liveProps)
            {
                list.Add(new DynamicLivePropDescriptor(prop, _onSetProp));
            }

            if (_inspect is { Found: true })
            {
                list.Add(new ReadOnlyInfoDescriptor("Tag", _inspect.Tag, "Element"));
                if (!string.IsNullOrEmpty(_inspect.Id))
                    list.Add(new ReadOnlyInfoDescriptor("Id", _inspect.Id, "Element"));
                list.Add(new ReadOnlyInfoDescriptor("Classes", _inspect.Classes, "Element"));
                list.Add(new ReadOnlyInfoDescriptor("Component", _inspect.ComponentName, "Element"));
                list.Add(new ReadOnlyInfoDescriptor("Source", _inspect.SourcePath, "Element"));
                list.Add(new ReadOnlyInfoDescriptor("Bounds", $"{_inspect.X:0.#}, {_inspect.Y:0.#} ({_inspect.Width:0.#} × {_inspect.Height:0.#})", "Layout"));
                list.Add(new ReadOnlyInfoDescriptor("Display", _inspect.Display, "Layout"));
                list.Add(new ReadOnlyInfoDescriptor("Background", _inspect.Background, "Appearance"));
                list.Add(new ReadOnlyInfoDescriptor("Padding", $"{_inspect.PaddingTop:0.#}, {_inspect.PaddingRight:0.#}, {_inspect.PaddingBottom:0.#}, {_inspect.PaddingLeft:0.#}", "Layout"));
                list.Add(new ReadOnlyInfoDescriptor("Margin", $"{_inspect.MarginTop:0.#}, {_inspect.MarginRight:0.#}, {_inspect.MarginBottom:0.#}, {_inspect.MarginLeft:0.#}", "Layout"));
            }

            return new PropertyDescriptorCollection(list.ToArray());
        }

        sealed class DynamicLivePropDescriptor : PropertyDescriptor
        {
            readonly AwAuiLivePropItem _item;
            readonly Action<string, string> _onSetProp;
            readonly bool _isBool;

            public DynamicLivePropDescriptor(AwAuiLivePropItem item, Action<string, string> onSetProp)
                : base(item.Name, new Attribute[] { new CategoryAttribute("AwAUI Live Props"), new DescriptionAttribute($"Live preview property ({item.TypeName})") })
            {
                _item = item;
                _onSetProp = onSetProp;
                _isBool = string.Equals(item.TypeName, "Boolean", StringComparison.OrdinalIgnoreCase);
            }

            public override Type ComponentType => typeof(AwAuiSelectionObject);
            public override bool IsReadOnly => false;
            public override Type PropertyType => _isBool ? typeof(bool) : typeof(string);
            public override bool CanResetValue(object component) => false;
            public override void ResetValue(object component) { }
            public override bool ShouldSerializeValue(object component) => false;

            public override object GetValue(object component)
            {
                if (_isBool)
                    return string.Equals(_item.CurrentValue, "true", StringComparison.OrdinalIgnoreCase);
                return _item.CurrentValue ?? string.Empty;
            }

            public override void SetValue(object component, object value)
            {
                string str = value?.ToString() ?? string.Empty;
                _item.CurrentValue = str;
                _onSetProp(_item.Name, str);
            }
        }

        sealed class ReadOnlyInfoDescriptor : PropertyDescriptor
        {
            readonly string _value;

            public ReadOnlyInfoDescriptor(string name, string value, string category)
                : base(name, new Attribute[] { new CategoryAttribute(category), ReadOnlyAttribute.Yes })
            {
                _value = value ?? string.Empty;
            }

            public override Type ComponentType => typeof(AwAuiSelectionObject);
            public override bool IsReadOnly => true;
            public override Type PropertyType => typeof(string);
            public override bool CanResetValue(object component) => false;
            public override object GetValue(object component) => _value;
            public override void ResetValue(object component) { }
            public override void SetValue(object component, object value) { }
            public override bool ShouldSerializeValue(object component) => false;
        }
    }
}
