using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.Serialization;
using Autodesk.Revit.DB;

namespace NonModeled
{
    internal sealed partial class ProjectService
    {
        private static string QuantityGroup(ScheduleGroup group) => string.Concat(group.Grouping
            .OrderBy(value => value.Id.ToString(), StringComparer.Ordinal).Select(value => value.Id + "=" + value.Key));

        private ILookup<string, ScheduleMember> ScheduleMembersByType(IEnumerable<ScheduleMember> members) =>
            members.Where(member => member.Type != null && !IsPlaceholder(member.Element as FamilyInstance))
                .ToLookup(member => member.Type.UniqueId, StringComparer.Ordinal);

        private static IEnumerable<ScheduleMember> QuantityMembers(ILookup<string, ScheduleMember> byType, string type, string group) =>
            byType[type].Where(member => group == "" || QuantityGroup(member.Group) == group);

        private List<ScheduleMember> CollectQuantityMembers(ViewSchedule view)
        {
            var members = new List<ScheduleMember>();
            if (!view.Definition.IncludeLinkedFiles) ReadScheduleGroups(view, members);
            return members;
        }

        private Parameter ResolveSourceParameter(ScheduleMember member, QuantityParameter basis)
        {
            var parameter = FindQuantityParameter(member.Element, basis);
            if ((parameter == null || !parameter.HasValue) && member.Type != null)
                return FindQuantityParameter(member.Type, basis) ?? parameter;
            return parameter;
        }

        private static ForgeTypeId QuantityUnit(Parameter parameter, out bool length)
        {
            var unit = GetQuantityUnit(parameter);
            length = unit != null && UnitUtils.IsValidUnit(SpecTypeId.Length, unit);
            return length ? UnitTypeId.Meters : unit;
        }

        public List<ScheduleQuantityOption> ScheduleQuantityParameters(string id, ScheduleQuantitySource source)
        {
            var byType = ScheduleMembersByType(CollectQuantityMembers(GetSchedule(id)));
            var members = QuantityMembers(byType, source.Type, source.Group).ToList();
            if (members.Count == 0) throw new InvalidOperationException("Источник не найден.");
            var options = new List<ScheduleQuantityOption>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var sample = members[0];
            foreach (var parameter in sample.Element.Parameters.Cast<Parameter>().Concat(sample.Type.Parameters.Cast<Parameter>()))
            {
                string name = parameter.Definition?.Name;
                if (string.IsNullOrWhiteSpace(name) || (parameter.StorageType != StorageType.Integer &&
                    parameter.StorageType != StorageType.Double && parameter.StorageType != StorageType.String)) continue;
                var basis = IdentifyQuantityParameter(parameter, name);
                if (basis == null || !seen.Add(QuantityParameter.Key(basis))) continue;
                var resolved = ResolveSourceParameter(sample, basis);
                if (resolved == null) continue;
                var unit = QuantityUnit(resolved, out bool length);
                if (!TryQuantity(resolved, false, out _)) continue;
                options.Add(new ScheduleQuantityOption
                {
                    Parameter = basis, Unit = unit?.TypeId, UnitLabel = length ? "м" : unit == null ? null : LabelUtils.GetLabelForUnit(unit),
                    Priority = basis.Id == nameof(BuiltInParameter.CURVE_ELEM_LENGTH) || basis.Id == nameof(BuiltInParameter.INSTANCE_LENGTH_PARAM)
                        ? 0 : name == Quantity ? 1 : 2
                });
            }
            return options.OrderBy(option => option.Priority).ThenBy(option => option.Parameter.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        public decimal ScheduleQuantityTotal(string id, ScheduleQuantitySource source, ScheduleQuantityOption option) =>
            ReadScheduleSourceTotal(ScheduleMembersByType(CollectQuantityMembers(GetSchedule(id))),
                source.Type, source.Group, option.Parameter, option.Unit);

        private bool TryScheduleTotal(IEnumerable<ScheduleMember> members, QuantityParameter basis, ForgeTypeId unit, out decimal total)
        {
            total = 0;
            foreach (var member in members)
            {
                var parameter = ResolveSourceParameter(member, basis);
                decimal amount;
                if (unit != null)
                {
                    if (parameter?.StorageType != StorageType.Double || !parameter.HasValue || GetQuantityUnit(parameter) == null)
                        return false;
                    amount = Convert.ToDecimal(UnitUtils.ConvertFromInternalUnits(parameter.AsDouble(), unit), CultureInfo.InvariantCulture);
                }
                else if (!TryQuantity(parameter, false, out amount)) return false;
                if (amount < 0) return false;
                total += amount;
            }
            return true;
        }

        private decimal ResolveScheduleQuantity(ILookup<string, ScheduleMember> byType, ScheduleQuantityRule rule)
        {
            if (rule?.Parameter == null || string.IsNullOrEmpty(rule.SourceType) || rule.SourceGroup == null || rule.Coefficient < 0)
                throw new InvalidOperationException("Настройка расчёта повреждена.");
            decimal total = ReadScheduleSourceTotal(byType, rule.SourceType, rule.SourceGroup, rule.Parameter, rule.Unit);
            return ScheduleQuantityRule.Calculate(total, rule.Coefficient);
        }

        private decimal ReadScheduleSourceTotal(ILookup<string, ScheduleMember> byType, string type, string group,
            QuantityParameter basis, string unitId)
        {
            var members = QuantityMembers(byType, type, group).ToList();
            if (members.Count == 0) throw new InvalidOperationException("Источник не найден.");
            var unit = string.IsNullOrEmpty(unitId) ? null : new ForgeTypeId(unitId);
            if (unit != null && !UnitUtils.IsUnit(unit)) throw new InvalidOperationException("Единица измерения источника недоступна.");
            if (!TryScheduleTotal(members, basis, unit, out decimal total))
                throw new InvalidOperationException($"Проверьте значения параметра «{basis.Name}» у элементов источника.");
            return total;
        }

        private void PrepareScheduleQuantity(ViewSchedule view, Record draft, ScheduleQuantityRule rule, ScheduleParameterMap map)
        {
            if (rule == null) return;
            string restriction = QuantityRestriction(view.Definition, map);
            if (restriction != null) throw new InvalidOperationException(restriction);
            var byType = ScheduleMembersByType(CollectQuantityMembers(view));
            draft.Values[Quantity] = Numbers.Write(ResolveScheduleQuantity(byType, rule));
        }

        private string QuantityRestriction(ScheduleDefinition definition, ScheduleParameterMap map) =>
            GroupingFields(definition).Any(field => MatchesScheduleField(map, Quantity, field.ParameterId, field.GetName()))
                ? "Расчёт количества недоступен, когда оно задаёт раздел спецификации." : null;

        private Dictionary<string, ScheduleQuantityStatus> ReadScheduleQuantities(ScheduleDefinition definition, List<ScheduleMember> members,
            IReadOnlyDictionary<string, Record> positions)
        {
            var result = new Dictionary<string, ScheduleQuantityStatus>(StringComparer.Ordinal);
            if (!positions.Values.Any(position => position.Values.ContainsKey(ScheduleQuantityRule.RecordKey))) return result;
            var byType = ScheduleMembersByType(members);
            foreach (var member in members)
            {
                if (!positions.TryGetValue(member.Element.UniqueId, out Record position) ||
                    !position.Values.TryGetValue(ScheduleQuantityRule.RecordKey, out string stored)) continue;
                var state = new ScheduleQuantityStatus { Position = position, Group = member.Group };
                try
                {
                    var rule = Json.Read<ScheduleQuantityRule>(stored);
                    state.SourceLabel = rule?.SourceLabel;
                    var map = ScheduleParameterMap.Read(position);
                    string restriction = QuantityRestriction(definition, map);
                    if (restriction != null) throw new InvalidOperationException(restriction);
                    var parameter = MappedScheduleParameter(member.Element, map, Quantity);
                    if (parameter == null || parameter.IsReadOnly || parameter.StorageType == StorageType.ElementId ||
                        parameter.StorageType == StorageType.None)
                        throw new InvalidOperationException("Количество позиции недоступно для записи.");
                    state.Previous = TryQuantity(parameter, false, out decimal previous) ? Numbers.Write(previous) : "—";
                    decimal current = ResolveScheduleQuantity(byType, rule);
                    if (parameter.StorageType == StorageType.Integer && current > int.MaxValue)
                        throw new InvalidOperationException("Рассчитанное количество превышает допустимое значение.");
                    state.Current = current;
                }
                catch (SerializationException) { state.Error = "Настройка расчёта повреждена."; }
                catch (OverflowException) { state.Error = "Рассчитанное количество превышает допустимое значение."; }
                catch (InvalidOperationException error) { state.Error = error.Message; }
                result.Add(member.Element.UniqueId, state);
            }
            return result;
        }

        private Dictionary<(int Column, string Caption), HashSet<ScheduleMember>> ScheduleQuantityIndex(
            List<ScheduleField> fields, List<ScheduleMember> members)
        {
            var index = new Dictionary<(int, string), HashSet<ScheduleMember>>();
            for (int column = 0; column < fields.Count; column++)
            {
                var field = fields[column];
                if (field.ParameterId == ElementId.InvalidElementId ||
                    (field.FieldType != ScheduleFieldType.Instance && field.FieldType != ScheduleFieldType.ElementType)) continue;
                foreach (var member in members)
                {
                    foreach (string caption in QuantityIdentity(member, field).Where(value => !string.IsNullOrWhiteSpace(value)))
                    {
                        var key = (column, caption.Trim());
                        if (!index.TryGetValue(key, out var matches)) index.Add(key, matches = new HashSet<ScheduleMember>());
                        matches.Add(member);
                    }
                }
            }
            return index;
        }

        private IEnumerable<string> QuantityIdentity(ScheduleMember member, ScheduleField field)
        {
            var parameter = EffectiveScheduleParameter(member.Element, member.Type, field.ParameterId);
            if (parameter?.StorageType == StorageType.String)
                yield return parameter.AsString();
            if (parameter?.StorageType == StorageType.ElementId)
            {
                yield return parameter.AsValueString();
                yield return document.GetElement(parameter.AsElementId())?.Name;
            }
            if (!(member.Type is ElementType type) ||
                !int.TryParse(field.ParameterId.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int id)) yield break;
            switch ((BuiltInParameter)id)
            {
                case BuiltInParameter.ELEM_TYPE_PARAM:
                case BuiltInParameter.SYMBOL_NAME_PARAM:
                    yield return type.Name;
                    break;
                case BuiltInParameter.ELEM_FAMILY_PARAM:
                    yield return type.FamilyName;
                    break;
                case BuiltInParameter.ELEM_FAMILY_AND_TYPE_PARAM:
                    yield return type.FamilyName + ": " + type.Name;
                    yield return type.FamilyName + ":" + type.Name;
                    break;
            }
        }

        private void DescribeCalculationRow(SchedulePreviewRow row,
            Dictionary<(int Column, string Caption), HashSet<ScheduleMember>> index,
            ILookup<string, ScheduleMember> byType, Dictionary<string, ScheduleQuantityStatus> statuses,
            List<ScheduleMember> exactMatches, IDictionary<(string Type, string Group), ScheduleQuantitySource> sources,
            ISet<ScheduleGroup> parentScope)
        {
            HashSet<ScheduleMember> candidates = null;
            for (int column = 0; column < row.Cells.Length; column++)
            {
                var caption = row.Cells[column]?.Trim();
                if (string.IsNullOrEmpty(caption) || !index.TryGetValue((column, caption), out var matches)) continue;
                if (candidates == null) candidates = new HashSet<ScheduleMember>(matches.Where(member =>
                    (row.Group == null || member.Group == row.Group) && (parentScope == null || parentScope.Contains(member.Group))));
                else candidates.IntersectWith(matches);
            }
            foreach (var member in candidates ?? (IEnumerable<ScheduleMember>)Array.Empty<ScheduleMember>())
                if (statuses.TryGetValue(member.Element.UniqueId, out var state)) row.Calculations.Add(state);
            if (exactMatches.Count == 1 && statuses.TryGetValue(exactMatches[0].Element.UniqueId, out var exact) &&
                !row.Calculations.Contains(exact))
                row.Calculations.Add(exact);

            if (candidates == null || candidates.Count == 0 ||
                candidates.Any(member => member.Type == null || IsPlaceholder(member.Element as FamilyInstance))) return;
            var first = candidates.First();
            if (candidates.Any(member => member.Group != first.Group || member.Type.Id != first.Type.Id)) return;
            row.Group = first.Group;
            string type = first.Type.UniqueId;
            string group = QuantityGroup(first.Group);
            var key = (type, group);
            if (sources.ContainsKey(key)) return;
            string label = first.Type is ElementType elementType && !string.IsNullOrWhiteSpace(elementType.FamilyName)
                ? elementType.FamilyName + " · " + elementType.Name : first.Type.Name;
            string name = row.Cells.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim();
            if (!string.IsNullOrWhiteSpace(name) && name != first.Type.Name && name != label) label = name + " · " + label;
            sources.Add(key, new ScheduleQuantitySource
            {
                Type = type, Group = group, Label = label + " — " + first.Group.Caption, Count = QuantityMembers(byType, type, group).Count()
            });
        }
    }
}
