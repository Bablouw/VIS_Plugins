using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.UI;

namespace CopyRoomTags
{
    internal static class TagCopy
    {
        private const double PositionTolerance = 0.1 / 304.8;

        internal static CopyResult Run(ViewPlan target, RevitLinkInstance link,
            IReadOnlyList<ViewPlan> plans, bool replace)
        {
            var result = new CopyResult();
            var sourceDocument = link.GetLinkDocument();
            var transform = link.GetTotalTransform();
            var inputs = new List<TagPlacement>();
            var seen = new HashSet<ElementId>();
            foreach (var plan in plans)
            {
                var insideCrop = AnnotationCropTest(plan);
                foreach (var tag in VisibleRoomTags(plan))
                {
                    if (tag.IsHidden(plan) || seen.Contains(tag.Id))
                        continue;

                    var room = tag.IsOrphaned || tag.IsTaggingLink || tag.TaggedLocalRoomId == ElementId.InvalidElementId
                        ? null
                        : sourceDocument.GetElement(tag.TaggedLocalRoomId) as Room;
                    if (room == null)
                    {
                        seen.Add(tag.Id);
                        result.Skip($"«{plan.Name}», марка {tag.Id} — нет помещения в выбранной связи.");
                        continue;
                    }

                    if (!insideCrop(tag.TagHeadPosition))
                        continue;

                    seen.Add(tag.Id);
                    inputs.Add(TagPlacement.Read(tag, room.Id, room.Number, transform));
                }
            }

            if (inputs.Count == 0)
                return result;

            var document = target.Document;
            var viewTags = VisibleRoomTags(target)
                .Concat(new FilteredElementCollector(document).OfCategory(BuiltInCategory.OST_RoomTags)
                    .OwnedByView(target.Id).WhereElementIsNotElementType().OfType<RoomTag>())
                .GroupBy(tag => tag.Id).Select(group => group.First());
            var existing = viewTags
                .Where(tag => !tag.IsOrphaned && tag.IsTaggingLink
                    && tag.TaggedRoomId?.LinkInstanceId == link.Id)
                .ToLookup(tag => tag.TaggedRoomId.LinkedElementId);

            var loadedTypes = new Dictionary<ElementId, ElementId>();
            var failures = new CommitFailures(result);
            using (var transaction = new Transaction(document, App.Title))
            {
                transaction.Start();
                transaction.SetFailureHandlingOptions(transaction.GetFailureHandlingOptions()
                    .SetFailuresPreprocessor(failures).SetClearAfterRollback(true).SetForcedModalHandling(true));

                foreach (var group in inputs.GroupBy(input => input.RoomId))
                {
                    var requested = new List<TagPlacement>();
                    foreach (var placement in group)
                    {
                        if (requested.Any(earlier => earlier.Matches(placement)))
                            result.Matched++;
                        else
                            requested.Add(placement);
                    }

                    var unmatched = existing[group.Key].ToList();
                    var newTags = new List<TagPlacement>();
                    foreach (var placement in requested)
                    {
                        var match = unmatched.FindIndex(tag =>
                            placement.Matches(TagPlacement.Read(tag, group.Key, placement.RoomNumber, Transform.Identity)));
                        if (match >= 0)
                        {
                            unmatched.RemoveAt(match);
                            result.Matched++;
                        }
                        else
                        {
                            newTags.Add(placement);
                        }
                    }

                    var remove = replace ? unmatched : new List<RoomTag>();
                    if (newTags.Count == 0 && remove.Count == 0)
                        continue;

                    if (remove.Any(tag => tag.Pinned || tag.GroupId != ElementId.InvalidElementId
                        || tag.OwnerViewId != target.Id))
                    {
                        result.Skip($"Помещение {requested[0].RoomNumber} — прежняя марка закреплена, входит в группу или принадлежит другому виду.",
                            Math.Max(newTags.Count, 1));
                        continue;
                    }

                    var resolvedInRoom = new Dictionary<ElementId, ElementId>();
                    var copiedTypes = 0;
                    using (var roomTransaction = new SubTransaction(document))
                    {
                        roomTransaction.Start();
                        try
                        {
                            foreach (var placement in newTags)
                            {
                                var sourceType = placement.Type;
                                if (!loadedTypes.TryGetValue(sourceType.Id, out var typeId)
                                    && !resolvedInRoom.TryGetValue(sourceType.Id, out typeId))
                                {
                                    var targetType = FindType(document, sourceType);
                                    if (targetType == null)
                                    {
                                        targetType = CopyType(document, sourceType);
                                        copiedTypes++;
                                    }
                                    typeId = targetType.Id;
                                    resolvedInRoom.Add(sourceType.Id, typeId);
                                }
                                CreateTag(target, link, placement, typeId);
                            }

                            if (remove.Count != 0)
                            {
                                var oldIds = new HashSet<ElementId>(remove.Select(tag => tag.Id));
                                var deleted = document.Delete(oldIds);
                                if (deleted.Count != oldIds.Count || deleted.Any(id => !oldIds.Contains(id)))
                                    throw new InvalidOperationException("Удаление прежней марки затрагивает другие элементы.");
                            }

                            if (roomTransaction.Commit() != TransactionStatus.Committed)
                                throw new InvalidOperationException("Revit отклонил изменения марок помещения.");

                            foreach (var type in resolvedInRoom)
                                loadedTypes[type.Key] = type.Value;
                            result.Created += newTags.Count;
                            result.Removed += remove.Count;
                            result.TypesLoaded += copiedTypes;
                        }
                        catch (Exception exception) when (!(exception is Autodesk.Revit.Exceptions.RegenerationFailedException))
                        {
                            if (roomTransaction.GetStatus() == TransactionStatus.Started)
                                roomTransaction.RollBack();
                            result.Skip($"Помещение {requested[0].RoomNumber} — {exception.Message}", Math.Max(newTags.Count, 1));
                        }
                    }
                }

                if (transaction.Commit() != TransactionStatus.Committed)
                    result.RolledBack = true;
            }
            return result;
        }

        private static IEnumerable<RoomTag> VisibleRoomTags(ViewPlan view)
        {
            return new FilteredElementCollector(view.Document, view.Id)
                .WherePasses(new RoomTagFilter()).Cast<RoomTag>();
        }

        private static Func<XYZ, bool> AnnotationCropTest(ViewPlan view)
        {
            if (!view.CropBoxActive || view.get_Parameter(BuiltInParameter.VIEWER_ANNOTATION_CROP_ACTIVE)?.AsInteger() != 1)
                return point => true;

            var box = view.CropBox;
            using (var manager = view.GetCropRegionShapeManager())
            {
                var inverse = box.Transform.Inverse;
                var left = box.Min.X - manager.LeftAnnotationCropOffset;
                var right = box.Max.X + manager.RightAnnotationCropOffset;
                var bottom = box.Min.Y - manager.BottomAnnotationCropOffset;
                var top = box.Max.Y + manager.TopAnnotationCropOffset;
                return point =>
                {
                    var local = inverse.OfPoint(point);
                    return local.X >= left && local.X <= right && local.Y >= bottom && local.Y <= top;
                };
            }
        }

        private static RoomTagType FindType(Document document, RoomTagType source)
        {
            return new FilteredElementCollector(document).OfCategory(BuiltInCategory.OST_RoomTags)
                .WhereElementIsElementType().OfType<RoomTagType>()
                .FirstOrDefault(type => SameType(type, source));
        }

        private static RoomTagType CopyType(Document target, RoomTagType source)
        {
            using (var options = new CopyPasteOptions())
            {
                options.SetDuplicateTypeNamesHandler(new KeepTargetTypes());
                ElementTransformUtils.CopyElements(source.Document, new[] { source.Id }, target, null, options);
            }
            return FindType(target, source) ?? throw new InvalidOperationException(
                $"Не удалось загрузить семейство «{source.FamilyName}», тип «{source.Name}».");
        }

        private static bool SameType(RoomTagType first, RoomTagType second)
        {
            return first.FamilyName == second.FamilyName && first.Name == second.Name;
        }

        private static void CreateTag(ViewPlan view, RevitLinkInstance link, TagPlacement pose, ElementId type)
        {
            var document = view.Document;
            var initial = pose.LeaderEnd ?? pose.Head;
            var tag = document.Create.NewRoomTag(new LinkElementId(link.Id, pose.RoomId),
                new UV(initial.X, initial.Y), view.Id);
            if (tag == null)
                throw new InvalidOperationException("Revit не создал марку на текущем плане.");

            if (tag.GetTypeId() != type)
            {
                var newId = tag.ChangeTypeId(type);
                if (newId != ElementId.InvalidElementId)
                    tag = (RoomTag)document.GetElement(newId);
            }
            if (tag.TagOrientation != pose.Orientation)
                tag.TagOrientation = pose.Orientation;

            if (tag.HasLeader != (pose.LeaderEnd != null))
                tag.HasLeader = pose.LeaderEnd != null;

            if (!SamePoint(tag.TagHeadPosition, pose.Head))
                tag.TagHeadPosition = pose.Head;

            if (pose.LeaderEnd != null)
            {
                if (!SamePoint(tag.LeaderEnd, pose.LeaderEnd))
                    tag.LeaderEnd = pose.LeaderEnd;
                if (pose.Elbow != null)
                    tag.LeaderElbow = pose.Elbow;
                else if (tag.HasElbow)
                    tag.LeaderElbow = (pose.Head + pose.LeaderEnd) * 0.5;
            }

            if (tag.IsOrphaned || !tag.IsTaggingLink || tag.TaggedRoomId?.LinkInstanceId != link.Id
                || tag.TaggedRoomId.LinkedElementId != pose.RoomId || !SamePoint(tag.TagHeadPosition, pose.Head))
                throw new InvalidOperationException("Revit не сохранил привязку или положение марки.");
        }

        private static bool SamePoint(XYZ first, XYZ second)
        {
            if (first == null || second == null)
                return first == second;

            return Math.Abs(first.X - second.X) <= PositionTolerance
                && Math.Abs(first.Y - second.Y) <= PositionTolerance;
        }

        private sealed class TagPlacement
        {
            internal ElementId RoomId { get; private set; }
            internal string RoomNumber { get; private set; }
            internal RoomTagType Type { get; private set; }
            internal XYZ Head { get; private set; }
            internal XYZ LeaderEnd { get; private set; }
            internal XYZ Elbow { get; private set; }
            internal SpatialElementTagOrientation Orientation { get; private set; }

            internal static TagPlacement Read(RoomTag tag, ElementId room, string number, Transform transform)
            {
                return new TagPlacement
                {
                    RoomId = room,
                    RoomNumber = number,
                    Type = tag.RoomTagType,
                    Head = transform.OfPoint(tag.TagHeadPosition),
                    LeaderEnd = tag.HasLeader ? transform.OfPoint(tag.LeaderEnd) : null,
                    Elbow = tag.HasLeader && tag.HasElbow ? transform.OfPoint(tag.LeaderElbow) : null,
                    Orientation = tag.TagOrientation
                };
            }

            internal bool Matches(TagPlacement other)
            {
                if (!SameType(Type, other.Type) || Orientation != other.Orientation
                    || !SamePoint(Head, other.Head) || !SamePoint(LeaderEnd, other.LeaderEnd))
                    return false;

                if (LeaderEnd == null)
                    return true;

                var midpoint = (Head + LeaderEnd) * 0.5;
                return SamePoint(Elbow ?? midpoint, other.Elbow ?? midpoint);
            }
        }

        private sealed class KeepTargetTypes : IDuplicateTypeNamesHandler
        {
            public DuplicateTypeAction OnDuplicateTypeNamesFound(DuplicateTypeNamesHandlerArgs args)
                => DuplicateTypeAction.UseDestinationTypes;
        }

        private sealed class CommitFailures : IFailuresPreprocessor
        {
            private readonly CopyResult result;

            internal CommitFailures(CopyResult result) => this.result = result;

            public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
            {
                var errors = accessor.GetFailureMessages()
                    .Where(failure => failure.GetSeverity() >= FailureSeverity.Error).ToList();
                foreach (var error in errors)
                    result.AddDetail(error.GetDescriptionText());

                return errors.Count == 0 ? FailureProcessingResult.Continue : FailureProcessingResult.ProceedWithRollBack;
            }
        }
    }

    internal sealed class CopyResult
    {
        private const int DetailLimit = 25;
        private readonly List<string> details = new List<string>();
        private int detailCount;

        internal int Created { get; set; }
        internal int Removed { get; set; }
        internal int Matched { get; set; }
        internal int TypesLoaded { get; set; }
        internal int Skipped { get; private set; }
        internal bool RolledBack { get; set; }

        internal void Skip(string detail, int count = 1)
        {
            Skipped += count;
            AddDetail(detail);
        }

        internal void AddDetail(string detail)
        {
            detailCount++;
            if (details.Count < DetailLimit)
                details.Add(detail);
        }

        internal void Show()
        {
            var dialog = new TaskDialog(App.Title)
            {
                MainInstruction = RolledBack ? "Revit отменил изменения" :
                    Created + Removed + Matched + Skipped == 0 ? "На выбранных планах нет марок помещений" :
                    "Копирование завершено",
                MainContent = RolledBack ? "Изменения на текущем плане не сохранены." :
                    $"Добавлено марок: {Created}\nУдалено прежних марок: {Removed}\n" +
                    $"Совпадений: {Matched}\nЗагружено типов марок: {TypesLoaded}\nПропущено: {Skipped}",
                CommonButtons = TaskDialogCommonButtons.Close
            };
            if (details.Count != 0)
            {
                if (detailCount > details.Count)
                    details.Add($"Ещё сообщений: {detailCount - details.Count}");

                dialog.ExpandedContent = string.Join("\n", details);
            }
            dialog.Show();
        }
    }
}
