using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace HiddenElementsViewer
{
    [Transaction(TransactionMode.Manual)]
    [Regeneration(RegenerationOption.Manual)]
    public sealed class ShowHiddenElementsCommand : IExternalCommand
    {
        private static readonly HashSet<long> ExcludedCategories = new HashSet<long>
        {
            (long)BuiltInCategory.OST_RvtLinks,
            (long)BuiltInCategory.OST_Viewers,
            (long)BuiltInCategory.OST_PipeCurvesCenterLine,
            (long)BuiltInCategory.OST_FlexPipeCurvesCenterLine,
            (long)BuiltInCategory.OST_PipeFittingCenterLine,
            (long)BuiltInCategory.OST_DuctCurvesCenterLine,
            (long)BuiltInCategory.OST_FlexDuctCurvesCenterLine,
            (long)BuiltInCategory.OST_DuctFittingCenterLine,
            (long)BuiltInCategory.OST_FabricationPipeworkCenterLine,
            (long)BuiltInCategory.OST_FabricationDuctworkCenterLine,
            (long)BuiltInCategory.OST_CableTrayCenterLine,
            (long)BuiltInCategory.OST_CableTrayFittingCenterLine,
            (long)BuiltInCategory.OST_ConduitCenterLine,
            (long)BuiltInCategory.OST_ConduitFittingCenterLine,
            (long)BuiltInCategory.OST_FabricationContainmentCenterLine
        };

        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                UIApplication application = commandData.Application;
                UIDocument uiDocument = application.ActiveUIDocument;
                Document document = uiDocument?.Document;
                View view = document?.ActiveView;
                if (document == null || view == null)
                {
                    TaskDialog.Show("Скрытые элементы", "Нет открытого проекта и активного вида.");
                    return Result.Cancelled;
                }

                if (view.IsTemplate)
                {
                    TaskDialog.Show("Скрытые элементы", "Команда недоступна для шаблона вида.");
                    return Result.Cancelled;
                }

                List<Element> hiddenElements = FindHiddenElements(document, view);
                if (hiddenElements.Count == 0)
                {
                    TaskDialog.Show(
                        "Скрытые элементы",
                        "На активном виде нет элементов, вручную скрытых командой «Скрыть на виде — Элементы»."
                    );
                    return Result.Succeeded;
                }

                HiddenElementNode root = BuildTree(document, hiddenElements);
                App.ShowInspector(document, view, root, hiddenElements.Count, application.MainWindowHandle);
                return Result.Succeeded;
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException)
            {
                return Result.Cancelled;
            }
            catch (Exception ex)
            {
                message = ex.Message;
                TaskDialog.Show("Скрытые элементы", "Не удалось обработать скрытые элементы.\n\n" + ex.Message);
                return Result.Failed;
            }
        }

        private static List<Element> FindHiddenElements(Document document, View view)
        {
            var result = new List<Element>();
            foreach (Element element in new FilteredElementCollector(document).WhereElementIsNotElementType())
            {
                try
                {
                    if (IsEligibleHiddenElement(element, view))
                        result.Add(element);
                }
                catch (Autodesk.Revit.Exceptions.ArgumentException)
                {
                    // Некоторые служебные элементы неприменимы к конкретному типу вида.
                }
            }
            return result;
        }

        internal static bool IsEligibleHiddenElement(Element element, View view)
        {
            return element != null && view != null &&
                !element.Id.Equals(view.Id) &&
                !(element is View candidateView && candidateView.IsTemplate) &&
                !IsExcluded(element) && element.CanBeHidden(view) && element.IsHidden(view);
        }

        private static bool IsExcluded(Element element)
        {
            if (element is RevitLinkInstance || element is ImportInstance import && import.IsLinked)
                return true;

            // Revit also exposes internal view representations without a category.
            // They are plain Elements with view parameters, not the actual View
            // or a section/elevation marker. Do not exclude unrelated uncategorized elements.
            if (element.GetType() == typeof(Element) && element.Category == null &&
                element.get_Parameter(BuiltInParameter.VIEW_NAME) != null)
                return true;

            // Compare stable API category IDs, including parents of subcategories.
            for (Category category = element.Category; category != null; category = category.Parent)
            {
                if (ExcludedCategories.Contains(GetElementIdValue(category.Id)))
                    return true;
            }

            return false;
        }

        private static HiddenElementNode BuildTree(Document document, IReadOnlyCollection<Element> elements)
        {
            var root = new HiddenElementNode($"Скрытые элементы — {elements.Count}");
            var categories = elements
                .GroupBy(GetCategoryName)
                .OrderBy(group => group.Key, StringComparer.CurrentCultureIgnoreCase);

            foreach (IGrouping<string, Element> category in categories)
            {
                var categoryNode = new HiddenElementNode($"{category.Key} — {category.Count()}");
                root.Add(categoryNode);

                var types = category
                    .GroupBy(element => GetTypeName(document, element))
                    .OrderBy(group => group.Key, StringComparer.CurrentCultureIgnoreCase);
                foreach (IGrouping<string, Element> type in types)
                {
                    var typeNode = new HiddenElementNode($"{type.Key} — {type.Count()}");
                    categoryNode.Add(typeNode);
                    foreach (Element element in type.OrderBy(item => GetElementIdValue(item.Id)))
                    {
                        string elementName = GetElementName(element);
                        typeNode.Add(new HiddenElementNode($"{elementName} [{GetElementIdValue(element.Id)}]", element.Id));
                    }
                }
            }
            return root;
        }

        private static string GetCategoryName(Element element)
        {
            try
            {
                return string.IsNullOrWhiteSpace(element.Category?.Name)
                    ? "Без категории"
                    : element.Category.Name;
            }
            catch
            {
                return "Без категории";
            }
        }

        private static string GetTypeName(Document document, Element element)
        {
            try
            {
                var elementType = document.GetElement(element.GetTypeId()) as ElementType;
                if (elementType == null)
                    return "Без типа";

                string family = elementType.FamilyName;
                string type = ((Element)elementType).Name;
                if (string.IsNullOrWhiteSpace(family))
                    return string.IsNullOrWhiteSpace(type) ? "Без типа" : type;
                if (string.IsNullOrWhiteSpace(type) || string.Equals(family, type, StringComparison.CurrentCultureIgnoreCase))
                    return family;
                return family + ": " + type;
            }
            catch
            {
                return "Без типа";
            }
        }

        private static string GetElementName(Element element)
        {
            try
            {
                return string.IsNullOrWhiteSpace(element.Name) ? "Элемент" : element.Name;
            }
            catch
            {
                return "Элемент";
            }
        }

        private static long GetElementIdValue(ElementId id)
        {
#if REVIT2024
            return id.Value;
#else
            return id.IntegerValue;
#endif
        }
    }
}
