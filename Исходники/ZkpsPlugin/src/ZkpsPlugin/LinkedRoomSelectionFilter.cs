using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.UI.Selection;

namespace ZkpsPlugin
{
    internal sealed class LinkedRoomSelectionFilter : ISelectionFilter
    {
        private readonly Document _hostDocument;
        private readonly ElementId _linkId;

        public LinkedRoomSelectionFilter(Document hostDocument, ElementId linkId)
        {
            _hostDocument = hostDocument;
            _linkId = linkId;
        }

        public bool AllowElement(Element element) => element is RevitLinkInstance && RevitId.Value(element.Id) == RevitId.Value(_linkId);

        public bool AllowReference(Reference reference, XYZ position)
        {
            if (reference == null || RevitId.Value(reference.ElementId) != RevitId.Value(_linkId))
                return false;

            var link = _hostDocument.GetElement(reference.ElementId) as RevitLinkInstance;
            Document linkedDocument = link?.GetLinkDocument();
            return linkedDocument?.GetElement(reference.LinkedElementId) is Room;
        }
    }
}
