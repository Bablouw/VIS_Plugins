using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;

namespace NonModeled
{
    internal sealed partial class ProjectService
    {
        private readonly ScheduleSettingsStore scheduleSettings = new ScheduleSettingsStore();

        private ScheduleParameterMap ReadScheduleParameterMap(ViewSchedule view)
        {
            var local = scheduleSettings.Read();
            if (local != null) return local;
            // Until the first local save, use a map from the previous edition as the starting point.
            var entity = view.GetEntity(schema);
            return (entity.IsValid() ? Json.Read<ScheduleParameterMap>(entity.Get<string>(Payload)) : null) ?? new ScheduleParameterMap();
        }

        public ScheduleSettings ReadScheduleSettings(string id)
        {
            var view = GetSchedule(id);
            var result = new ScheduleSettings { Map = ReadScheduleParameterMap(view) };
            var sample = new FilteredElementCollector(document).OfClass(typeof(FamilyInstance)).Cast<FamilyInstance>().FirstOrDefault(IsPlaceholder);
            if (sample != null) ReadScheduleOptions(sample, result);
            else
            {
                using (var probe = new Transaction(document, "Прочитать параметры семейства"))
                {
                    if (probe.Start() != TransactionStatus.Started)
                        throw new InvalidOperationException("Не удалось прочитать параметры семейства.");
                    try { ReadScheduleOptions(CreateInstance(), result); }
                    finally { probe.RollBack(); }
                }
            }
            return result;
        }

        private void ReadScheduleOptions(FamilyInstance sample, ScheduleSettings result)
        {
            foreach (Parameter parameter in sample.Parameters)
            {
                if (parameter.IsReadOnly || (parameter.StorageType != StorageType.String &&
                    parameter.StorageType != StorageType.Integer && parameter.StorageType != StorageType.Double)) continue;
                string name = parameter.Definition?.Name;
                if (string.IsNullOrWhiteSpace(name)) continue;
                var reference = IdentifyQuantityParameter(parameter, name);
                if (reference == null) continue;
                result.Options.Add(new ScheduleParameterOption
                {
                    ParameterId = parameter.Id.ToString(), Reference = reference, Caption = name,
                    CanHoldQuantity = GetQuantityUnit(parameter) == null
                });
            }
            result.Options.Sort((left, right) => StringComparer.CurrentCultureIgnoreCase.Compare(left.Caption, right.Caption));
            foreach (var duplicate in result.Options.GroupBy(option => option.Caption).Where(group => group.Count() > 1))
                foreach (var option in duplicate) option.Caption += $" [{option.Reference.Kind}, {option.ParameterId}]";
        }

        public void SaveScheduleSettings(ScheduleParameterMap map, ScheduleSettings settings)
        {
            var used = new HashSet<string>(StringComparer.Ordinal);
            foreach (var field in ScheduleParameterMap.Fields.Concat(ScheduleParameterMap.GroupFields))
            {
                if (!map.Includes(field.Key))
                {
                    if (field.Key == FreePosition.Name || field.Key == Quantity)
                        throw new InvalidOperationException($"Для поля «{field.Caption}» нужен параметр.");
                    continue;
                }
                var criterion = map.Reference(field.Key);
                var option = criterion == null
                    ? settings.Options.FirstOrDefault(value => value.Reference.Name == field.Key)
                    : settings.Match(criterion);
                bool unavailable = option == null &&
                    QuantityParameter.Key(criterion) != QuantityParameter.Key(settings.Map.Reference(field.Key));
                if (criterion != null && (unavailable || field.Key == Quantity && option?.CanHoldQuantity == false))
                    throw new InvalidOperationException($"Параметр для поля «{field.Caption}» недоступен.");
                if (option != null && !used.Add(option.ParameterId))
                    throw new InvalidOperationException($"Параметр «{option.Reference.Name}» назначен нескольким полям.");
            }
            scheduleSettings.Save(map);
        }

        private QuantityParameter ScheduleReference(ElementId id)
        {
            if (int.TryParse(id.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int code) && code < 0)
                return new QuantityParameter { Kind = QuantityParameterKind.BuiltIn, Id = ((BuiltInParameter)code).ToString() };
            if (document.GetElement(id) is SharedParameterElement shared)
                return new QuantityParameter { Kind = QuantityParameterKind.Shared, Id = shared.GuidValue.ToString("D") };
            if (document.GetElement(id) is ParameterElement project)
                return new QuantityParameter { Kind = QuantityParameterKind.Project, Id = project.UniqueId };
            return null;
        }

        private bool MatchesScheduleField(ScheduleParameterMap map, string role, ElementId id, string name)
        {
            if (!map.Includes(role)) return false;
            var parameter = map.Reference(role);
            if (parameter == null) return role == name;
            var found = ScheduleReference(id);
            return QuantityParameter.Key(parameter) == QuantityParameter.Key(found) ||
                (parameter.Kind == QuantityParameterKind.Project && found?.Kind == QuantityParameterKind.Project &&
                name == parameter.Name && document.GetElement(parameter.Id) == null);
        }

        private Parameter MappedScheduleParameter(Element item, ScheduleParameterMap map, string role)
        {
            var reference = map.Reference(role);
            if (reference == null) return GetParameter(item, role);
            var parameter = FindQuantityParameter(item, reference);
            if (parameter != null || reference.Kind != QuantityParameterKind.Project || document.GetElement(reference.Id) != null)
                return parameter;
            var fallback = GetParameter(item, reference.Name);
            return fallback != null && IdentifyQuantityParameter(fallback, reference.Name)?.Kind == QuantityParameterKind.Project
                ? fallback : null;
        }

        private void WriteMappedScheduleValues(FamilyInstance item, ScheduleParameterMap map, Dictionary<string, string> fields)
        {
            foreach (var field in fields)
                WriteParameter(item, MappedScheduleParameter(item, map, field.Key), map.Name(field.Key), field.Value, true, field.Key == Quantity);
        }

        private bool HasMappedValue(Dictionary<string, string> fields, ScheduleParameterMap map, ScheduleValue filter) =>
            fields.Keys.Any(role => MatchesScheduleField(map, role, filter.Id, filter.Name));

        private string ScheduleGroupCaption(ScheduleParameterMap map, ElementId id, string name)
        {
            var matched = ScheduleParameterMap.GroupFields.FirstOrDefault(field => MatchesScheduleField(map, field.Key, id, name));
            return matched.Caption ?? ScheduleParameterMap.GroupFields.FirstOrDefault(field => field.Key == name).Caption;
        }

        private void WriteMappedScheduleGrouping(FamilyInstance item, ScheduleParameterMap map,
            IEnumerable<ScheduleValue> grouping, IEnumerable<ScheduleValue> filters)
        {
            if (!ScheduleParameterMap.GroupFields.Any(field => map.Reference(field.Key) != null)) return;
            var values = grouping.Concat(filters).ToList();
            foreach (var role in ScheduleParameterMap.GroupFields)
            {
                if (map.Reference(role.Key) == null) continue;
                var source = values.FirstOrDefault(value => value.Name == role.Key);
                if (source == null) continue;
                // Revit controls both of these parameters when they are part of the actual section or filters.
                if (values.Any(value => MatchesScheduleField(map, role.Key, value.Id, value.Name))) continue;
                var parameter = MappedScheduleParameter(item, map, role.Key);
                string name = map.Name(role.Key);
                if (parameter == null || parameter.IsReadOnly)
                    throw new InvalidOperationException($"Параметр группировки «{name}» недоступен у семейства 999_Пустышка.");
                if (source.Storage == parameter.StorageType && (source.Storage != StorageType.Double || GetQuantityUnit(parameter) == null))
                    WriteScheduleValue(parameter, source, name, true);
                else
                    WriteParameter(item, parameter, name, source.Caption ?? Convert.ToString(source.Raw, CultureInfo.CurrentCulture), true);
            }
        }
    }
}
