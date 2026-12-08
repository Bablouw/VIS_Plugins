using System.Collections.Generic;
using Autodesk.Revit.DB;

namespace HiddenElementsViewer
{
    internal sealed class HiddenElementNode
    {
        private bool? _isChecked;

        internal HiddenElementNode(string text, ElementId elementId = null)
        {
            Text = text;
            ElementId = elementId;
            Children = new List<HiddenElementNode>();
            _isChecked = false;
        }

        internal string Text { get; }
        internal ElementId ElementId { get; }
        internal List<HiddenElementNode> Children { get; }
        internal HiddenElementNode Parent { get; private set; }
        internal System.Windows.Controls.CheckBox CheckBox { get; set; }
        internal bool? IsChecked => _isChecked;
        internal bool IsLeaf => ElementId != null;

        internal void Add(HiddenElementNode child)
        {
            child.Parent = this;
            Children.Add(child);
        }

        internal void SetChecked(bool value)
        {
            SetCheckedFromParent(value);
            Parent?.RefreshFromChildren();
        }

        internal IEnumerable<ElementId> SelectedElementIds()
        {
            if (IsLeaf && _isChecked == true)
                yield return ElementId;

            foreach (HiddenElementNode child in Children)
            foreach (ElementId id in child.SelectedElementIds())
                yield return id;
        }

        private void SetCheckedFromParent(bool value)
        {
            _isChecked = value;
            RefreshCheckBox();
            foreach (HiddenElementNode child in Children)
                child.SetCheckedFromParent(value);
        }

        private void RefreshFromChildren()
        {
            bool allChecked = Children.Count > 0;
            bool allUnchecked = Children.Count > 0;
            foreach (HiddenElementNode child in Children)
            {
                allChecked &= child._isChecked == true;
                allUnchecked &= child._isChecked == false;
            }

            _isChecked = allChecked ? true : allUnchecked ? false : (bool?)null;
            RefreshCheckBox();
            Parent?.RefreshFromChildren();
        }

        private void RefreshCheckBox()
        {
            if (CheckBox != null)
                CheckBox.IsChecked = _isChecked;
        }
    }
}
