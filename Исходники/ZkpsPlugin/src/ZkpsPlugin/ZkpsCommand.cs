using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace ZkpsPlugin
{
    [Transaction(TransactionMode.Manual)]
    [Regeneration(RegenerationOption.Manual)]
    public sealed class ZkpsCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                UIDocument uiDocument = commandData.Application.ActiveUIDocument;
                Document document = uiDocument?.Document;
                View view = document?.ActiveView;
                if (document == null || view == null)
                {
                    message = "Нет открытого проекта Revit.";
                    return Result.Failed;
                }
                if (view.ViewType == ViewType.ThreeD || view.ViewType == ViewType.Schedule || view.ViewType == ViewType.DrawingSheet)
                {
                    TaskDialog.Show("ЗКПС", "Откройте плановый вид, на котором можно создавать линии детализации и типовые аннотации.");
                    return Result.Cancelled;
                }

                IList<LinkChoice> links = new FilteredElementCollector(document)
                    .OfClass(typeof(RevitLinkInstance))
                    .Cast<RevitLinkInstance>()
                    .Where(x => x.GetLinkDocument() != null)
                    .OrderBy(x => x.Name)
                    .Select(x => new LinkChoice { Instance = x })
                    .ToList();
                if (links.Count == 0)
                {
                    TaskDialog.Show("ЗКПС", "В проекте нет загруженных связанных моделей Revit.");
                    return Result.Cancelled;
                }

                IList<LineStyleChoice> lineStyles = ReadLineStyles(document);
                if (lineStyles.Count == 0)
                {
                    TaskDialog.Show("ЗКПС", "В проекте не найдены доступные типы линий.");
                    return Result.Cancelled;
                }

                IList<TagChoice> tags = FamilyService.EnsureLoaded(document)
                    .Select(x => new TagChoice { Symbol = x })
                    .ToList();

                var state = new ZkpsDialogState();
                while (true)
                {
                    var window = new ZkpsWindow(links, lineStyles, tags, state);
                    if (window.ShowDialog() != true)
                        return Result.Cancelled;

                    state = window.State ?? state;
                    if (window.SelectRoomsRequested)
                    {
                        try
                        {
                            IList<Reference> references = uiDocument.Selection.PickObjects(
                                Autodesk.Revit.UI.Selection.ObjectType.LinkedElement,
                                new LinkedRoomSelectionFilter(document, state.Link.Id),
                                "Выберите помещения в выбранной связи и нажмите «Готово»");
                            state.RoomIds = references.Select(x => x.LinkedElementId)
                                .GroupBy(RevitId.Value)
                                .Select(x => x.First())
                                .ToList();
                        }
                        catch (Autodesk.Revit.Exceptions.OperationCanceledException)
                        {
                            // Возвращаем окно с прежними настройками и выбранными помещениями.
                        }
                        continue;
                    }

                    if (window.Settings == null)
                        return Result.Cancelled;
                    CreateZkps(document, view, window.Settings);
                    return Result.Succeeded;
                }
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException)
            {
                return Result.Cancelled;
            }
            catch (Exception ex)
            {
                message = ex.Message;
                TaskDialog.Show("ЗКПС", "Не удалось создать ЗКПС.\n\n" + ex.Message);
                return Result.Failed;
            }
        }

        private static IList<LineStyleChoice> ReadLineStyles(Document document)
        {
            Category lines = Category.GetCategory(document, BuiltInCategory.OST_Lines);
            var result = new List<LineStyleChoice>();
            if (lines?.SubCategories == null)
                return result;

            foreach (Category category in lines.SubCategories)
            {
                GraphicsStyle style = category.GetGraphicsStyle(GraphicsStyleType.Projection);
                if (style != null)
                    result.Add(new LineStyleChoice { Style = style });
            }
            return result.OrderBy(x => x.ToString()).ToList();
        }

        private static void CreateZkps(Document document, View view, ZkpsSettings settings)
        {
            GeometryResult geometry = GeometryService.Build(view, settings.Link, settings.RoomIds,
                settings.OffsetMillimeters, settings.OffsetOutward, settings.MinimumSegmentMillimeters);

            using (var transaction = new Transaction(document, "Создание ЗКПС"))
            {
                transaction.Start();
                foreach (IList<XYZ> loop in geometry.Loops)
                {
                    for (int i = 0; i < loop.Count; i++)
                    {
                        XYZ start = loop[i];
                        XYZ end = loop[(i + 1) % loop.Count];
                        if (start.DistanceTo(end) < document.Application.ShortCurveTolerance)
                            continue;
                        DetailCurve detailCurve = document.Create.NewDetailCurve(view, Line.CreateBound(start, end));
                        detailCurve.LineStyle = settings.LineStyle;
                    }
                }

                if (!settings.TagSymbol.IsActive)
                {
                    settings.TagSymbol.Activate();
                    document.Regenerate();
                }

                FamilyInstance tag = document.Create.NewFamilyInstance(geometry.TagPoint, settings.TagSymbol, view);
                Parameter number = tag.LookupParameter("Номер ЗКПС");
                if (number == null || number.IsReadOnly || number.StorageType != StorageType.String)
                    throw new InvalidOperationException("В марке отсутствует доступный текстовый параметр экземпляра «Номер ЗКПС».");
                number.Set(settings.MarkNumber);
                transaction.Commit();
            }
        }
    }
}
