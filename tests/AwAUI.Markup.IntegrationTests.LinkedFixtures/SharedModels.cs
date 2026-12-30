using AwAUI.UI;

namespace LinkedAppHost.Models
{
    public partial class LinkedChip : Component
    {
        public string Label { get; set; } = "";

        protected override Node Build() => new Span { Class = "linked-chip", Children = { Label } };
    }
}

namespace LinkedAppHost.ScreenModels
{
    public sealed record BookEntry(string Name);
}
