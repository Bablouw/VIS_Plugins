using System.Collections.Generic;
using Autodesk.Revit.DB;

namespace ZkpsPlugin
{
    internal sealed class LinkChoice
    {
        public RevitLinkInstance Instance { get; set; }
        public override string ToString() => Instance?.Name ?? "<связь недоступна>";
    }

    internal sealed class LineStyleChoice
    {
        public GraphicsStyle Style { get; set; }
        public override string ToString() => Style?.GraphicsStyleCategory?.Name ?? "<тип линий недоступен>";
    }

    internal sealed class TagChoice
    {
        public FamilySymbol Symbol { get; set; }
        public override string ToString() => Symbol == null ? "<марка недоступна>" : Symbol.FamilyName + " : " + Symbol.Name;
    }

    internal sealed class ZkpsSettings
    {
        public RevitLinkInstance Link { get; set; }
        public GraphicsStyle LineStyle { get; set; }
        public FamilySymbol TagSymbol { get; set; }
        public List<ElementId> RoomIds { get; set; } = new List<ElementId>();
        public string Prefix { get; set; }
        public int Section { get; set; }
        public int Floor { get; set; }
        public int NumberOnFloor { get; set; }
        public double OffsetMillimeters { get; set; }
        public bool OffsetOutward { get; set; }
        public double MinimumSegmentMillimeters { get; set; }
        public string MarkNumber => (Prefix ?? string.Empty).Trim() + Section + "." + Floor + "." + NumberOnFloor;
    }

    internal sealed class ZkpsDialogState
    {
        public RevitLinkInstance Link { get; set; }
        public GraphicsStyle LineStyle { get; set; }
        public FamilySymbol TagSymbol { get; set; }
        public List<ElementId> RoomIds { get; set; } = new List<ElementId>();
        public string PrefixText { get; set; } = string.Empty;
        public string SectionText { get; set; } = "1";
        public string FloorText { get; set; } = "1";
        public string NumberText { get; set; } = "1";
        public string OffsetText { get; set; } = "200";
        public string MinimumText { get; set; } = "100";
        public bool OffsetOutward { get; set; } = true;
    }
}
