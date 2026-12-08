using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;

namespace NonModeled
{
    internal sealed partial class ProjectService
    {
        public string ActiveSchedule => (document.ActiveView as ViewSchedule)?.UniqueId;

        public List<Choice> Schedules() => new FilteredElementCollector(document).OfClass(typeof(ViewSchedule)).Cast<ViewSchedule>()
            .Where(view => !view.IsTemplate && !view.IsTitleblockRevisionSchedule && !view.Definition.IsKeySchedule &&
                !view.Definition.IsMaterialTakeoff)
            .OrderBy(view => view.Name).Select(view => new Choice(view.UniqueId, view.Name)).ToList();

        public ScheduleSnapshot ReadSchedule(string id)
        {
            var view = GetSchedule(id);
            var definition = view.Definition;
            var visibleFields = definition.GetFieldOrder().Select(definition.GetField).Where(field => !field.IsHidden).ToList();
            using (var table = view.GetTableData())
            using (var body = table.GetSectionData(SectionType.Body))
            {
                var map = ReadScheduleParameterMap(view);
                var result = new ScheduleSnapshot
                {
                    Columns = Enumerable.Range(0, body.NumberOfColumns).Select(index => index < visibleFields.Count
                        ? visibleFields[index].ColumnHeading : "Колонка " + (index + 1)).ToList(),
                    ParameterMap = map,
                    HasPosition = map.Reference(ScheduleParameterMap.Position) != null ||
                        visibleFields.Any(field => field.GetName() == ScheduleParameterMap.Position)
                };
                var members = new List<ScheduleMember>();
                if (family.FamilyCategory == null || definition.CategoryId != ElementId.InvalidElementId &&
                    definition.CategoryId != family.FamilyCategory.Id)
                    result.AddError = "Эта спецификация относится к другой категории семейства.";
                else if (!FilteredElementCollector.IsViewValidForElementIteration(document, view.Id))
                    result.AddError = "Для этого вида Revit нельзя проверить попадание новой позиции в спецификацию.";
                else
                {
                    result.CanConfigure = true;
                    result.Groups = ReadScheduleGroups(view, members);
                    DescribeSectionFields(definition, result);
                }
                if (result.AddError == null && result.Groups.Count == 0)
                    result.AddError = "В спецификации пока нет разделов с доступными параметрами группировки.";
                for (int index = body.FirstRowNumber; body.NumberOfRows > 0 && index <= body.LastRowNumber; index++)
                {
                    var cells = Enumerable.Range(body.FirstColumnNumber, body.NumberOfColumns)
                        .Select(column => view.GetCellText(SectionType.Body, index, column)).ToArray();
                    result.Rows.Add(new SchedulePreviewRow { Cells = cells });
                }
                if (result.Groups.Count > 0)
                    LinkScheduleRows(view, result, visibleFields, members);
                return result;
            }
        }

        private void DescribeSectionFields(ScheduleDefinition definition, ScheduleSnapshot snapshot)
        {
            var grouping = GroupingFields(definition);
            if (grouping.Count == 0)
            {
                var candidate = AvailableHeadingField(definition, snapshot.ParameterMap);
                if (candidate == null)
                {
                    snapshot.SectionError = "Включите заголовки в настройках «Сортировка/Группирование» спецификации Revit.";
                    return;
                }
                snapshot.HeadingToEnable = candidate.GetName(document);
                snapshot.SectionFields.Add(new ScheduleSectionField(candidate.ParameterId.ToString(), snapshot.HeadingToEnable, "",
                    ScheduleGroupCaption(snapshot.ParameterMap, candidate.ParameterId, snapshot.HeadingToEnable)));
                return;
            }

            if (grouping.Any(field => field.ParameterId == ElementId.InvalidElementId) ||
                grouping.Select(field => field.ParameterId).Distinct().Count() != grouping.Count)
            {
                snapshot.SectionError = "Для добавления заголовка нужны отдельные параметры группировки экземпляров.";
                return;
            }
            var filters = FixedScheduleFilters(definition).ToLookup(value => value.Id);
            foreach (var field in grouping)
            {
                snapshot.SectionFields.Add(new ScheduleSectionField(field.ParameterId.ToString(), field.GetName(),
                    filters[field.ParameterId].FirstOrDefault()?.Caption ?? "",
                    ScheduleGroupCaption(snapshot.ParameterMap, field.ParameterId, field.GetName())));
            }
        }

        private SchedulableField AvailableHeadingField(ScheduleDefinition definition, ScheduleParameterMap map)
        {
            var sorted = definition.GetSortGroupFields();
            var fields = definition.GetFieldOrder().Select(definition.GetField).ToList();
            var available = definition.GetSchedulableFields().Where(field => field.FieldType == ScheduleFieldType.Instance).ToList();
            var fixedParameters = new HashSet<ElementId>(FixedScheduleFilters(definition).Select(value => value.Id));
            foreach (var role in ScheduleParameterMap.GroupFields)
            {
                var candidate = available.FirstOrDefault(field => !fixedParameters.Contains(field.ParameterId) &&
                    MatchesScheduleField(map, role.Key, field.ParameterId, field.GetName(document)));
                if (candidate == null) continue;
                var existing = fields.FirstOrDefault(field => field.ParameterId == candidate.ParameterId && field.FieldType == candidate.FieldType);
                if (existing != null && !definition.CanSortByField(existing.FieldId)) continue;
                if (sorted.Count < 4 || existing != null && sorted.Any(sort => sort.FieldId.Equals(existing.FieldId)))
                    return candidate;
            }
            return null;
        }

        private static List<ScheduleField> GroupingFields(ScheduleDefinition definition)
        {
            var sorted = definition.GetSortGroupFields();
            int lastHeader = sorted.Select((field, index) => field.ShowHeader ? index : -1).DefaultIfEmpty(-1).Max();
            return sorted.Take(lastHeader + 1).Select(sort => definition.GetField(sort.FieldId)).ToList();
        }

        private static IEnumerable<ScheduleValue> FixedScheduleFilters(ScheduleDefinition definition) =>
            definition.GetFilters().Where(filter => filter.FilterType == ScheduleFilterType.Equal)
                .Select(filter => ScheduleValue.ReadFilter(definition.GetField(filter.FieldId), filter))
                .Where(value => value != null);

        public string AddScheduleSection(string id, ScheduleGroup basis, Record draft, IReadOnlyDictionary<string, string> sectionValues,
            string headingToEnable, ScheduleQuantityRule rule = null)
        {
            var view = GetSchedule(id);
            var definition = view.Definition;
            var map = ReadScheduleParameterMap(view);
            PrepareScheduleQuantity(view, draft, rule, map);
            var fields = FreePosition.ValuesToWrite(draft, null);
            string groupKey = null;
            Run("Добавить раздел спецификации", () =>
            {
                if (headingToEnable != null)
                {
                    var candidate = AvailableHeadingField(definition, map);
                    if (GroupingFields(definition).Count != 0 || candidate?.GetName(document) != headingToEnable)
                        throw new InvalidOperationException("Настройки группировки изменились. Откройте спецификацию заново.");
                    var field = definition.GetFieldOrder().Select(definition.GetField)
                        .FirstOrDefault(value => value.ParameterId == candidate.ParameterId && value.FieldType == candidate.FieldType);
                    if (field == null)
                    {
                        field = definition.AddField(candidate);
                        field.IsHidden = true;
                    }
                    var sorted = definition.GetSortGroupFields();
                    var sort = sorted.FirstOrDefault(value => value.FieldId.Equals(field.FieldId));
                    if (sort != null) sorted.Remove(sort);
                    sort = sort ?? new ScheduleSortGroupField(field.FieldId);
                    sort.ShowHeader = true;
                    sorted.Insert(0, sort);
                    definition.SetSortGroupFields(sorted);
                    document.Regenerate();
                }

                var grouping = GroupingFields(definition);
                if (grouping.Count == 0 || grouping.Any(field => !sectionValues.ContainsKey(field.ParameterId.ToString())))
                    throw new InvalidOperationException("Настройки группировки изменились. Откройте спецификацию заново.");
                if (string.IsNullOrWhiteSpace(sectionValues[grouping.Last().ParameterId.ToString()]))
                    throw new InvalidOperationException("Введите заголовок раздела.");

                var existing = ReadScheduleGroups(view, null);
                var item = CreateInstance();
                var type = document.GetElement(item.GetTypeId());
                WriteMappedScheduleValues(item, map, fields);
                var filters = FixedScheduleFilters(definition).Concat(basis?.Filters ?? Enumerable.Empty<ScheduleValue>())
                    .GroupBy(value => value.Id).Select(values => values.First()).ToList();
                foreach (var value in filters)
                    if (!HasMappedValue(fields, map, value)) WriteScheduleValue(item, value, false);
                foreach (var field in grouping)
                {
                    string input = sectionValues[field.ParameterId.ToString()].Trim();
                    var inherited = basis?.Grouping.FirstOrDefault(value => value.Id == field.ParameterId && value.Caption == input);
                    if (inherited != null)
                    {
                        if (!inherited.EqualsParameter(EffectiveScheduleParameter(item, type, field.ParameterId)))
                            WriteScheduleValue(item, inherited, true);
                        continue;
                    }
                    var parameter = FindScheduleParameter(item, field.ParameterId);
                    string name = field.GetName();
                    if (parameter == null || parameter.StorageType == StorageType.ElementId)
                        throw new InvalidOperationException($"Параметр группировки «{name}» недоступен для ввода у позиции.");
                    if (headingToEnable != null && field.ParameterId == grouping.Last().ParameterId && parameter.StorageType != StorageType.String)
                        throw new InvalidOperationException($"Для заголовка «{name}» нужен текстовый параметр.");
                    if (ScheduleValue.Read(field, parameter)?.Caption != input)
                        WriteParameter(item, parameter, name, input, true);
                }
                document.Regenerate();
                var values = ReadGrouping(item, grouping, type);
                if (values.Any(value => value == null))
                    throw new InvalidOperationException("Не удалось определить раздел новой позиции.");
                groupKey = string.Concat(values.Select(value => value.Key));
                if (existing.Any(group => group.Key == groupKey))
                    throw new InvalidOperationException("Такой раздел уже есть. Чтобы добавить в него позицию, нажмите «+» в конце раздела.");
                WriteMappedScheduleGrouping(item, map, values, filters);
                document.Regenerate();
                SaveSchedulePosition(view, new ScheduleGroup { Grouping = values }, draft, item, rule, map);
            });
            return groupKey;
        }

        public void AddSchedulePosition(string id, ScheduleGroup group, Record draft, ScheduleQuantityRule rule = null)
        {
            var view = GetSchedule(id);
            var map = ReadScheduleParameterMap(view);
            PrepareScheduleQuantity(view, draft, rule, map);
            var fields = FreePosition.ValuesToWrite(draft, null);
            Run("Добавить немоделируемую позицию в спецификацию", () =>
            {
                var item = CreateInstance();
                WriteMappedScheduleValues(item, map, fields);
                foreach (var value in group.Filters)
                {
                    if (!HasMappedValue(fields, map, value)) WriteScheduleValue(item, value, false);
                }
                foreach (var value in group.Grouping) WriteScheduleValue(item, value, true);
                WriteMappedScheduleGrouping(item, map, group.Grouping, group.Filters);
                document.Regenerate();
                SaveSchedulePosition(view, group, draft, item, rule, map);
            });
        }

        private void SaveSchedulePosition(ViewSchedule view, ScheduleGroup group, Record draft, FamilyInstance item, ScheduleQuantityRule rule,
            ScheduleParameterMap map)
        {
            VerifySchedulePosition(view, group, item);
            var applied = draft.Copy();
            applied.Kind = RecordKind.SchedulePosition;
            applied.Configuration = view.UniqueId;
            applied.Element = item.UniqueId;
            if (rule != null) applied.Values[ScheduleQuantityRule.RecordKey] = Json.Write(rule);
            map.Store(applied);
            WriteRecord(applied);
        }

        public void DeleteSchedulePosition(string id, ScheduleGroup group, string positionKey)
        {
            var view = GetSchedule(id);
            var position = ReadRecords().SingleOrDefault(record => record.Kind == RecordKind.SchedulePosition &&
                record.Configuration == id && record.Key == positionKey);
            var item = position == null ? null : FindInstance(position);
            if (item == null)
                throw new InvalidOperationException("Позиция больше недоступна. Откройте спецификацию заново.");
            VerifySchedulePosition(view, group, item);
            DeleteRows(new[] { position });
        }

        public int EditSchedulePositions(string id, IReadOnlyList<SchedulePreviewRow> rows, IReadOnlyCollection<string> quantityKeys)
        {
            var view = GetSchedule(id);
            var records = ReadRecords().Where(record => record.Kind == RecordKind.SchedulePosition && record.Configuration == id)
                .ToDictionary(record => record.Key);
            var calculations = quantityKeys.Count == 0 ? new List<ScheduleQuantityStatus>() :
                ReadScheduleQuantities(view.Definition, CollectQuantityMembers(view),
                    records.Values.Where(record => quantityKeys.Contains(record.Key) && !string.IsNullOrEmpty(record.Element))
                        .GroupBy(record => record.Element).Where(group => group.Count() == 1).ToDictionary(group => group.Key, group => group.Single()))
                    .Values.Where(state => state.NeedsUpdate).ToList();
            if (rows.Count == 0 && calculations.Count == 0) return 0;
            Run("Применить правки немоделируемых позиций", () =>
            {
                var edited = new Dictionary<string, (ScheduleGroup Group, FamilyInstance Instance)>();
                foreach (var row in rows.Where(row => row.HasEdits))
                {
                    if (!records.TryGetValue(row.PositionKey, out Record saved) || row.Group == null)
                        throw new InvalidOperationException("Строка больше не связана с добавленной позицией.");
                    var item = FindInstance(saved);
                    if (item == null) throw new InvalidOperationException("Позиция была удалена из проекта.");

                    var conflicts = row.Changes.Where(change => !change.Value.EqualsParameter(FindScheduleParameter(item, change.Value.Id))).ToList();
                    if (conflicts.Count > 0)
                        throw new InvalidOperationException($"Параметр «{conflicts[0].Value.Name}» изменился в модели. Откройте спецификацию заново.");

                    var updated = saved.Copy();
                    var map = ScheduleParameterMap.Read(saved);
                    foreach (var change in row.Changes)
                    {
                        var role = ScheduleParameterMap.Fields.FirstOrDefault(field =>
                            MatchesScheduleField(map, field.Key, change.Value.Id, change.Value.Name)).Key;
                        if (role != null) updated.Values[role] = row.Cells[change.Key];
                        else if (!ScheduleParameterMap.Fields.Any(field => field.Key == change.Value.Name))
                            updated.Values[change.Value.Name] = row.Cells[change.Key];
                    }
                    FreePosition.ValuesToWrite(updated, saved);
                    foreach (var change in row.Changes)
                        WriteParameter(item, FindScheduleParameter(item, change.Value.Id), change.Value.Name, row.Cells[change.Key], true,
                            MatchesScheduleField(map, Quantity, change.Value.Id, change.Value.Name));
                    WriteRecord(updated);
                    records[updated.Key] = updated;
                    edited[updated.Key] = (row.Group, item);
                }
                foreach (var state in calculations)
                {
                    var updated = records[state.Position.Key].Copy();
                    var item = FindInstance(updated);
                    if (item == null) throw new InvalidOperationException("Позиция была удалена из проекта.");
                    string quantity = Numbers.Write(state.Current.Value);
                    var map = ScheduleParameterMap.Read(updated);
                    WriteParameter(item, MappedScheduleParameter(item, map, Quantity), map.Name(Quantity), quantity, true, true);
                    updated.Values[Quantity] = quantity;
                    WriteRecord(updated);
                    edited[updated.Key] = (state.Group, item);
                }
                document.Regenerate();
                foreach (var item in edited.Values) VerifySchedulePosition(view, item.Group, item.Instance);
            });
            return calculations.Count;
        }

        private void VerifySchedulePosition(ViewSchedule view, ScheduleGroup group, FamilyInstance item)
        {
            var visible = new FilteredElementCollector(document, view.Id).WhereElementIsNotElementType()
                .WherePasses(new ElementIdSetFilter(new[] { item.Id }));
            if (!visible.Any())
                throw new InvalidOperationException("Позиция не проходит фильтры выбранной спецификации. Проверьте введённые параметры.");
            var type = document.GetElement(item.GetTypeId());
            foreach (var value in group.Grouping)
                if (!value.EqualsParameter(EffectiveScheduleParameter(item, type, value.Id)))
                    throw new InvalidOperationException($"Позиция не попала в нужный раздел по параметру «{value.Name}».");
        }

        private ViewSchedule GetSchedule(string id)
        {
            return document.GetElement(id) as ViewSchedule
                ?? throw new InvalidOperationException("Спецификация больше недоступна в проекте.");
        }

        private List<ScheduleGroup> ReadScheduleGroups(ViewSchedule view, List<ScheduleMember> members)
        {
            var definition = view.Definition;
            var groupingFields = GroupingFields(definition);
            var headers = definition.GetSortGroupFields().Where(field => field.ShowHeader).ToList();
            var parentId = headers.Count > 1 ? definition.GetField(headers[0].FieldId).ParameterId : ElementId.InvalidElementId;
            var filterFields = definition.GetFilters().Select(filter => definition.GetField(filter.FieldId))
                .Where(field => field.ParameterId != ElementId.InvalidElementId).GroupBy(field => field.ParameterId).Select(group => group.First()).ToList();
            var groups = new Dictionary<string, ScheduleGroup>(StringComparer.Ordinal);
            foreach (var element in new FilteredElementCollector(document, view.Id).WhereElementIsNotElementType())
            {
                var type = document.GetElement(element.GetTypeId());
                var values = ReadGrouping(element, groupingFields, type);
                if (values.Any(value => value == null)) continue;
                string key = string.Concat(values.Select(value => value.Key));
                if (!groups.TryGetValue(key, out ScheduleGroup group))
                {
                    var filters = filterFields.Select(field => ScheduleValue.Read(field, EffectiveScheduleParameter(element, type, field.ParameterId)))
                        .Where(value => value != null && !values.Any(field => field.Id == value.Id)).ToList();
                    group = new ScheduleGroup
                    {
                        Key = key,
                        SectionLabel = values.Count == 0 ? "Вся спецификация" : values.Last().Caption,
                        ParentLabel = values.FirstOrDefault(value => value.Id == parentId)?.Caption,
                        Caption = values.Count == 0 ? "Вся спецификация" :
                            string.Join(" / ", values.Select(value => string.IsNullOrWhiteSpace(value.Caption) ? "(пусто)" : value.Caption)),
                        Grouping = values,
                        Filters = filters
                    };
                    groups.Add(key, group);
                }
                members?.Add(new ScheduleMember { Group = group, Element = element, Type = type });
            }
            if (groups.Count == 0 && groupingFields.Count == 0)
                groups.Add("", new ScheduleGroup
                {
                    Key = "", Caption = "Вся спецификация", SectionLabel = "Вся спецификация",
                    Filters = FixedScheduleFilters(definition).ToList()
                });
            return groups.Values.OrderBy(group => group.Caption, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        private List<ScheduleValue> ReadGrouping(Element element, IEnumerable<ScheduleField> fields, Element type) =>
            fields.Select(field => ScheduleValue.Read(field, EffectiveScheduleParameter(element, type, field.ParameterId))).ToList();

        private void LinkScheduleRows(ViewSchedule view, ScheduleSnapshot snapshot, List<ScheduleField> visibleFields, List<ScheduleMember> members)
        {
            var definition = view.Definition;
            var sortFields = new HashSet<ScheduleFieldId>(definition.GetSortGroupFields().Select(field => field.FieldId));
            var columns = Enumerable.Range(0, Math.Min(snapshot.Columns.Count, visibleFields.Count)).Where(index =>
            {
                var field = visibleFields[index];
                return field.ParameterId != ElementId.InvalidElementId && (definition.IsItemized || sortFields.Contains(field.FieldId))
                    && !snapshot.Groups.All(group => group.Grouping.Any(value => value.Id == field.ParameterId));
            }).ToList();
            foreach (var member in members)
            {
                foreach (int column in columns)
                {
                    var parameter = EffectiveScheduleParameter(member.Element, member.Type, visibleFields[column].ParameterId);
                    if (parameter?.StorageType == StorageType.String)
                        member.Identity[column] = (parameter.AsString() ?? "").Trim();
                }
            }
            columns = columns.Where(index => members.Any(member => member.Identity.ContainsKey(index))).ToList();
            var eligible = definition.IncludeLinkedFiles ? new Dictionary<string, Record>() :
                ReadRecords().Where(record => record.Kind == RecordKind.SchedulePosition && record.Configuration == view.UniqueId &&
                    !string.IsNullOrEmpty(record.Element)).GroupBy(record => record.Element)
                    .Where(group => group.Count() == 1).ToDictionary(group => group.Key, group => group.Single());
            var quantityStatuses = ReadScheduleQuantities(definition, members, eligible);
            snapshot.QuantityStatuses.AddRange(quantityStatuses.Values);
            var sourceIndex = definition.IncludeLinkedFiles ? null : ScheduleQuantityIndex(visibleFields, members);
            var byType = ScheduleMembersByType(members);
            var sources = new Dictionary<(string Type, string Group), ScheduleQuantitySource>();
            var filterIds = new HashSet<ElementId>(definition.GetFilters().Select(filter => definition.GetField(filter.FieldId).ParameterId));
            var headings = snapshot.Groups.ToLookup(group => group.SectionLabel?.Trim(), StringComparer.Ordinal);
            var parents = snapshot.Groups.Where(group => !string.IsNullOrWhiteSpace(group.ParentLabel))
                .ToLookup(group => group.ParentLabel.Trim(), StringComparer.Ordinal);
            var active = snapshot.Groups.Count == 1 ? snapshot.Groups[0] : null;
            SchedulePreviewRow unresolvedHeading = null;
            string activeParent = null;
            HashSet<ScheduleGroup> parentScope = null;
            foreach (var row in snapshot.Rows)
            {
                var shown = row.Cells.Where(text => !string.IsNullOrWhiteSpace(text)).Take(2).ToArray();
                if (shown.Length == 1)
                {
                    string label = shown[0].Trim();
                    var possible = headings[label].Where(group => parentScope == null || parentScope.Contains(group)).Take(2).ToArray();
                    if (parents.Contains(label) && (activeParent != label || possible.Length == 0))
                    {
                        activeParent = label;
                        parentScope = new HashSet<ScheduleGroup>(parents[label]);
                        active = null;
                        unresolvedHeading = null;
                        row.IsGroup = true;
                        row.IsParentGroup = true;
                        continue;
                    }
                    if (possible.Length != 0)
                    {
                        active = possible.Length == 1 ? possible[0] : null;
                        row.Group = active;
                        row.IsGroup = true;
                        unresolvedHeading = active == null ? row : null;
                        continue;
                    }
                }
                if (shown.Length == 0) continue;
                var displayedKeys = columns.Where(index => !string.IsNullOrWhiteSpace(row.Cells[index])).ToList();
                var matching = displayedKeys.Count == 0 ? new List<ScheduleMember>()
                    : members.Where(member => (active == null || member.Group == active) &&
                        (parentScope == null || parentScope.Contains(member.Group)) &&
                        displayedKeys.All(index => member.Identity.TryGetValue(index, out string value) &&
                            string.Equals(value, row.Cells[index].Trim(), StringComparison.Ordinal))).ToList();
                var possibleGroups = matching.Select(member => member.Group).Distinct().Take(2).ToList();
                row.Group = possibleGroups.Count == 1 ? possibleGroups[0] : active;
                if (unresolvedHeading != null && row.Group != null &&
                    string.Equals(unresolvedHeading.Heading.Trim(), row.Group.SectionLabel?.Trim(), StringComparison.Ordinal))
                {
                    unresolvedHeading.Group = row.Group;
                    active = row.Group;
                    unresolvedHeading = null;
                }
                if (sourceIndex != null) DescribeCalculationRow(row, sourceIndex, byType, quantityStatuses, matching, sources, parentScope);
                if (matching.Count != 1 || !eligible.TryGetValue(matching[0].Element.UniqueId, out Record position)) continue;

                row.PositionKey = position.Key;
                row.OriginalCells = (string[])row.Cells.Clone();
                var map = position.Values.ContainsKey(ScheduleQuantityRule.RecordKey) ? ScheduleParameterMap.Read(position) : null;
                var used = new HashSet<ElementId>();
                foreach (int index in Enumerable.Range(0, Math.Min(row.Cells.Length, visibleFields.Count)))
                {
                    var field = visibleFields[index];
                    if (field.ParameterId == ElementId.InvalidElementId || filterIds.Contains(field.ParameterId)
                        || row.Group.Grouping.Any(value => value.Id == field.ParameterId) || !used.Add(field.ParameterId))
                        continue;
                    if (map != null && MatchesScheduleField(map, Quantity, field.ParameterId, field.GetName())) continue;
                    var parameter = FindScheduleParameter(matching[0].Element, field.ParameterId);
                    if (parameter == null || parameter.IsReadOnly || field.FieldType != ScheduleFieldType.Instance ||
                        parameter.StorageType == StorageType.None || parameter.StorageType == StorageType.ElementId)
                        continue;
                    row.EditableColumns.Add(index, ScheduleValue.Read(field, parameter));
                }
            }
            snapshot.QuantitySources.AddRange(sources.Values);
            snapshot.QuantityError = definition.IncludeLinkedFiles ? "Источники расчёта доступны в спецификациях текущей модели."
                : QuantityRestriction(definition, snapshot.ParameterMap);
            if (snapshot.Groups.Count == 1 && !snapshot.Rows.Any(row => row.IsGroup && row.Group != null))
            {
                var group = snapshot.Groups[0];
                snapshot.Rows.Insert(0, new SchedulePreviewRow { Cells = new[] { group.SectionLabel }, IsGroup = true, Group = group });
            }
            var ends = snapshot.Rows.Select((row, index) => new { row.Group, Index = index })
                .Where(item => item.Group != null).GroupBy(item => item.Group.Key)
                .Select(group => group.Last()).OrderByDescending(item => item.Index);
            foreach (var end in ends.ToList())
                snapshot.Rows.Insert(end.Index + 1, new SchedulePreviewRow
                {
                    Cells = Array.Empty<string>(), IsAddRow = true, Group = end.Group
                });
        }

        private sealed class ScheduleMember
        {
            public Element Element;
            public Element Type;
            public ScheduleGroup Group;
            public readonly Dictionary<int, string> Identity = new Dictionary<int, string>();
        }

        private Parameter EffectiveScheduleParameter(Element element, Element type, ElementId id)
        {
            var parameter = FindScheduleParameter(element, id);
            if (parameter == null || !parameter.HasValue)
                return FindScheduleParameter(type, id) ?? parameter;
            return parameter;
        }

        private Parameter FindScheduleParameter(Element element, ElementId id)
        {
            if (element == null || id == ElementId.InvalidElementId) return null;
            if (int.TryParse(id.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int number) && number < 0)
                return element.get_Parameter((BuiltInParameter)number);
            return document.GetElement(id) is ParameterElement parameter ? element.get_Parameter(parameter.GetDefinition()) : null;
        }

        private void WriteScheduleValue(Element element, ScheduleValue value, bool required) =>
            WriteScheduleValue(FindScheduleParameter(element, value.Id), value, value.Name, required);

        private static void WriteScheduleValue(Parameter parameter, ScheduleValue value, string name, bool required)
        {
            if (value.EqualsParameter(parameter)) return;
            if (parameter == null || parameter.IsReadOnly || parameter.StorageType != value.Storage)
            {
                if (required) throw new InvalidOperationException($"Параметр раздела «{name}» недоступен у семейства 999_Пустышка.");
                return;
            }

            bool written;
            switch (value.Storage)
            {
                case StorageType.String: written = parameter.Set((string)value.Raw); break;
                case StorageType.Integer: written = parameter.Set((int)value.Raw); break;
                case StorageType.Double: written = parameter.Set((double)value.Raw); break;
                case StorageType.ElementId: written = parameter.Set((ElementId)value.Raw); break;
                default: written = false; break;
            }
            if (!written && required)
                throw new InvalidOperationException($"Не удалось записать параметр раздела «{name}».");
        }
    }

    internal sealed class ScheduleSnapshot
    {
        public ScheduleParameterMap ParameterMap { get; set; }
        public bool CanConfigure { get; set; }
        public List<string> Columns { get; set; } = new List<string>();
        public List<SchedulePreviewRow> Rows { get; } = new List<SchedulePreviewRow>();
        public List<ScheduleGroup> Groups { get; set; } = new List<ScheduleGroup>();
        public bool HasPosition { get; set; }
        public string AddError { get; set; }
        public List<ScheduleSectionField> SectionFields { get; } = new List<ScheduleSectionField>();
        public string HeadingToEnable { get; set; }
        public string SectionError { get; set; }
        public List<ScheduleQuantitySource> QuantitySources { get; } = new List<ScheduleQuantitySource>();
        public List<ScheduleQuantityStatus> QuantityStatuses { get; } = new List<ScheduleQuantityStatus>();
        public string QuantityError { get; set; }
    }

    internal sealed class SchedulePreviewRow : INotifyPropertyChanged
    {
        private bool canAdd;
        public string[] Cells { get; set; }
        public bool IsGroup { get; set; }
        public bool IsParentGroup { get; set; }
        public bool IsAddRow { get; set; }
        public string Heading => Cells.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? "";
        public ScheduleGroup Group { get; set; }
        public string PositionKey { get; set; }
        public string[] OriginalCells { get; set; }
        public Dictionary<int, ScheduleValue> EditableColumns { get; } = new Dictionary<int, ScheduleValue>();
        public IEnumerable<KeyValuePair<int, ScheduleValue>> Changes => EditableColumns.Where(pair =>
            !string.Equals(Cells[pair.Key], OriginalCells[pair.Key], StringComparison.Ordinal));
        public bool HasEdits => Changes.Any();
        public bool CanEdit => EditableColumns.Count > 0;
        public List<ScheduleQuantityStatus> Calculations { get; } = new List<ScheduleQuantityStatus>();
        public bool HasQuantityChange => Calculations.Any(state => state.NeedsUpdate);
        public bool HasQuantityError => Calculations.Any(state => state.Error != null);
        public string QuantityCaption => string.Join("; ", Calculations.Select(state => state.Caption));
        public string QuantityDetails => string.Join(Environment.NewLine, Calculations.Select(state => state.Details));
        public bool CanAdd
        {
            get => canAdd;
            set
            {
                if (canAdd == value) return;
                canAdd = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CanAdd)));
            }
        }
        public event PropertyChangedEventHandler PropertyChanged;
    }

    internal sealed class ScheduleGroup
    {
        public string Key { get; set; }
        public string Caption { get; set; }
        public string SectionLabel { get; set; }
        public string ParentLabel { get; set; }
        public List<ScheduleValue> Grouping { get; set; } = new List<ScheduleValue>();
        public List<ScheduleValue> Filters { get; set; } = new List<ScheduleValue>();
        public string SectionValue(string key) => Grouping.FirstOrDefault(value => value.Id.ToString() == key)?.Caption;
    }

    internal sealed class ScheduleValue
    {
        public ElementId Id { get; private set; }
        public string Name { get; private set; }
        public string Caption { get; private set; }
        public StorageType Storage { get; private set; }
        public object Raw { get; private set; }
        public string Key
        {
            get
            {
                string text = Convert.ToString(Raw, CultureInfo.InvariantCulture) ?? "";
                return text.Length.ToString(CultureInfo.InvariantCulture) + ":" + text;
            }
        }

        public static ScheduleValue Read(ScheduleField field, Parameter parameter)
        {
            if (parameter == null || field.ParameterId == ElementId.InvalidElementId || parameter.StorageType == StorageType.None) return null;
            var raw = ReadValue(parameter);
            return new ScheduleValue { Id = field.ParameterId, Name = field.GetName(), Storage = parameter.StorageType, Raw = raw,
                Caption = parameter.StorageType == StorageType.String ? (string)raw :
                    parameter.AsValueString() ?? Convert.ToString(raw, CultureInfo.CurrentCulture) };
        }

        public static ScheduleValue ReadFilter(ScheduleField field, ScheduleFilter filter)
        {
            if (field.ParameterId == ElementId.InvalidElementId) return null;
            var value = new ScheduleValue { Id = field.ParameterId, Name = field.GetName() };
            if (filter.IsStringValue) { value.Storage = StorageType.String; value.Raw = filter.GetStringValue(); }
            else if (filter.IsIntegerValue) { value.Storage = StorageType.Integer; value.Raw = filter.GetIntegerValue(); }
            else if (filter.IsDoubleValue) { value.Storage = StorageType.Double; value.Raw = filter.GetDoubleValue(); }
            else if (filter.IsElementIdValue) { value.Storage = StorageType.ElementId; value.Raw = filter.GetElementIdValue(); }
            else return null;
            if (value.Storage == StorageType.String || value.Storage == StorageType.Integer)
                value.Caption = Convert.ToString(value.Raw, CultureInfo.CurrentCulture);
            return value;
        }

        public bool EqualsParameter(Parameter parameter) =>
            parameter != null && parameter.StorageType == Storage && Equals(ReadValue(parameter), Raw);

        private static object ReadValue(Parameter parameter)
        {
            switch (parameter.StorageType)
            {
                case StorageType.String: return parameter.AsString() ?? "";
                case StorageType.Integer: return parameter.AsInteger();
                case StorageType.Double: return parameter.AsDouble();
                case StorageType.ElementId: return parameter.AsElementId();
                default: return null;
            }
        }
    }
}
