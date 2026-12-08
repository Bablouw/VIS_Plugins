using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using Autodesk.Revit.DB.Structure;

namespace NonModeled
{
    internal sealed partial class ProjectService
    {
        public const string Quantity = FreePosition.Quantity;
        private const string FamilyName = "999_Пустышка";
        private const string ViewName = "Navisworks";
        private const string Payload = "Payload";
        private static readonly Guid SchemaId = new Guid("E0B47B33-7242-408F-AEE3-1C9103C632B8");
        private readonly Document document;
        private readonly Schema schema;
        private readonly Dictionary<string, ElementId> storedIds = new Dictionary<string, ElementId>();
        private readonly Dictionary<string, SourceGroup> sourceGroups = new Dictionary<string, SourceGroup>();
        private Family family;

        public ProjectService(Document document)
        {
            this.document = document;
            schema = Schema.Lookup(SchemaId) ?? CreateSchema();
        }

        private static Schema CreateSchema()
        {
            var builder = new SchemaBuilder(SchemaId);
            builder.SetSchemaName("NonModeledProjectRecord");
            builder.SetReadAccessLevel(AccessLevel.Public);
            builder.SetWriteAccessLevel(AccessLevel.Public);
            builder.AddSimpleField(Payload, typeof(string));
            return builder.Finish();
        }

        public string PersonalKey
        {
            get
            {
                string model = document.IsWorkshared
                    ? ModelPathUtils.ConvertModelPathToUserVisiblePath(document.GetWorksharingCentralModelPath())
                    : (string.IsNullOrEmpty(document.PathName) ? document.ProjectInformation.UniqueId : document.PathName);
                return document.Application.Username + "|" + model;
            }
        }

        public List<Record> ReadRecords()
        {
            var result = new List<Record>();
            foreach (var storage in new FilteredElementCollector(document).OfClass(typeof(DataStorage)).Cast<DataStorage>())
            {
                Entity entity = storage.GetEntity(schema);
                if (!entity.IsValid()) continue;
                Record row = Json.Read<Record>(entity.Get<string>(Payload));
                result.Add(row);
                storedIds[row.Key] = storage.Id;
            }
            return result;
        }

        private DataStorage FindStorage(string key)
        {
            return storedIds.TryGetValue(key, out ElementId id) ? document.GetElement(id) as DataStorage : null;
        }

        private void WriteRecord(Record record)
        {
            var storage = FindStorage(record.Key) ?? DataStorage.Create(document);
            var entity = new Entity(schema);
            entity.Set(Payload, Json.Write(record));
            storage.SetEntity(entity);
            storedIds[record.Key] = storage.Id;
        }

        private void RemoveRecord(Record record)
        {
            var storage = FindStorage(record.Key);
            if (storage != null) document.Delete(storage.Id);
        }

        public void EnsureFamily()
        {
            family = new FilteredElementCollector(document).OfClass(typeof(Family)).Cast<Family>()
                .FirstOrDefault(candidate => candidate.Name.Equals(FamilyName, StringComparison.OrdinalIgnoreCase));
            if (family != null) return;

            string path = Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location), FamilyName + ".rfa");
            if (!File.Exists(path)) throw new FileNotFoundException("Рядом с плагином не найден файл " + FamilyName + ".rfa.", path);
            Run("Загрузить семейство пустышки", () =>
            {
                if (!document.LoadFamily(path, out family) || family == null)
                    throw new InvalidOperationException("Revit не загрузил семейство " + FamilyName + ". Проверьте версию файла RFA.");
            });
        }

        private View ExportView() => new FilteredElementCollector(document).OfClass(typeof(View)).Cast<View>()
            .FirstOrDefault(view => !view.IsTemplate && view.Name.Equals(ViewName, StringComparison.OrdinalIgnoreCase));

        public string HideFromExport(bool warnIfMissing = true)
        {
            try
            {
                var view = ExportView();
                if (view == null) return warnIfMissing ? "В проекте не найден вид Navisworks." : null;
                if (!FilteredElementCollector.IsViewValidForElementIteration(document, view.Id))
                    return "Невозможно проверить видимость экземпляров на виде Navisworks.";

                var failures = new List<string>();
                var visible = new FilteredElementCollector(document, view.Id).OfClass(typeof(FamilyInstance))
                    .Cast<FamilyInstance>().Where(IsPlaceholder).Where(item => !item.IsHidden(view)).ToList();
                foreach (var item in visible)
                {
                    try { Run("Скрыть пустышку на виде Navisworks", () => Hide(view, item)); }
                    catch (Exception ex) { failures.Add($"{item.Id}: {ex.Message}"); }
                }
                return failures.Count == 0 ? null : "Не удалось скрыть некоторые пустышки.\n" + string.Join("\n", failures);
            }
            catch (Exception ex) { return "Не удалось проверить вид Navisworks.\n" + ex.Message; }
        }

        private bool IsPlaceholder(FamilyInstance item) => item?.Symbol?.Family?.Id == family.Id;

        private static void Hide(View view, Element item)
        {
            if (view == null || item.IsHidden(view)) return;
            if (!item.CanBeHidden(view)) throw new InvalidOperationException("Revit не разрешает скрыть экземпляр на виде Navisworks.");
            view.HideElements(new List<ElementId> { item.Id });
        }

        public List<Choice> ElementTypes()
        {
            return new FilteredElementCollector(document).WhereElementIsElementType().OfType<ElementType>()
                .Where(type => type.Category != null && type.Category.CategoryType == CategoryType.Model &&
                    !(type is FamilySymbol symbol && symbol.Family.Id == family.Id))
                .OrderBy(type => type.Category.Name).ThenBy(type => type.FamilyName).ThenBy(type => type.Name)
                .Select(type => new Choice(type.UniqueId, type.Name, type.Category.Name, type.FamilyName)).ToList();
        }

        public List<string> ProjectParameters() => new FilteredElementCollector(document)
            .OfClass(typeof(ParameterElement)).Cast<ParameterElement>()
            .Select(element => element.Name).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(name => name).ToList();

        public string ActiveWorkset => document.IsWorkshared
            ? document.GetWorksetTable().GetWorkset(document.GetWorksetTable().GetActiveWorksetId()).Name : "";

        public List<string> Worksets() => document.IsWorkshared
            ? new FilteredWorksetCollector(document).OfKind(WorksetKind.UserWorkset).Select(w => w.Name).OrderBy(n => n).ToList()
            : new List<string>();

        public bool HasInstance(Record record) => FindInstance(record) != null;

        private FamilyInstance FindInstance(Record record)
        {
            if (string.IsNullOrEmpty(record.Element)) return null;
            var result = document.GetElement(record.Element) as FamilyInstance;
            return IsPlaceholder(result) ? result : null;
        }

        public SizeProfile SizeProfileFor(string sourceType) => GetSources(sourceType).Profile;

        public List<SizeSample> Sizes(string sourceType) => GetSources(sourceType).Items.Select(source => source.Size).ToList();

        public List<QuantityOption> QuantityOptions(string sourceType)
        {
            var sources = GetSources(sourceType);
            if (sources.QuantityOptions != null) return sources.QuantityOptions;
            var options = new Dictionary<string, QuantityOption>();
            var seenIds = new HashSet<ElementId>();
            foreach (var source in sources.Items)
            {
                foreach (Parameter parameter in source.Element.Parameters)
                {
                    if (seenIds.Contains(parameter.Id)) continue;
                    string name = parameter.Definition?.Name;
                    if (string.IsNullOrWhiteSpace(name) || name == Quantity) continue;
                    if (parameter.StorageType != StorageType.Double && parameter.StorageType != StorageType.Integer &&
                        !(parameter.StorageType == StorageType.String && Numbers.Read(parameter.AsString(), out _)))
                        continue;
                    var identifier = IdentifyQuantityParameter(parameter, name);
                    if (identifier == null) continue;
                    seenIds.Add(parameter.Id);
                    string key = QuantityParameter.Key(identifier);
                    if (options.ContainsKey(key)) continue;
                    var unit = GetQuantityUnit(parameter);
                    options.Add(key, new QuantityOption(identifier, unit == null ? null : LabelUtils.GetLabelForUnit(unit)));
                }
            }
            sources.QuantityOptions = new List<QuantityOption> { new QuantityOption(QuantityParameter.Default()) };
            sources.QuantityOptions.AddRange(options.Values.OrderBy(option => option.Parameter.Name));
            return sources.QuantityOptions;
        }

        private QuantityParameter IdentifyQuantityParameter(Parameter parameter, string name)
        {
            if (parameter.Definition is InternalDefinition definition && definition.BuiltInParameter != BuiltInParameter.INVALID)
                return new QuantityParameter { Kind = QuantityParameterKind.BuiltIn, Id = definition.BuiltInParameter.ToString(), Name = name };
            if (parameter.IsShared)
                return new QuantityParameter { Kind = QuantityParameterKind.Shared, Id = parameter.GUID.ToString("D"), Name = name };
            if (document.GetElement(parameter.Id) is ParameterElement projectParameter)
                return new QuantityParameter { Kind = QuantityParameterKind.Project, Id = projectParameter.UniqueId, Name = name };
            return null;
        }

        private SourceGroup GetSources(string sourceType)
        {
            if (string.IsNullOrWhiteSpace(sourceType)) return new SourceGroup();
            if (sourceGroups.TryGetValue(sourceType, out SourceGroup cached)) return cached;

            var sources = new SourceGroup();
            if (document.GetElement(sourceType) is ElementType type && type.Category != null)
            {
                sources.TypeExists = true;
                var category = type.Category.Id;
                bool pipe = category == new ElementId(BuiltInCategory.OST_PipeCurves);
                bool tray = category == new ElementId(BuiltInCategory.OST_CableTray);
                if (pipe)
                    sources.Profile = SizeProfile.Diameter;
                else if (tray)
                    sources.Profile = SizeProfile.WidthHeight;
                else if (category == new ElementId(BuiltInCategory.OST_DuctCurves) && type is MEPCurveType duct)
                    sources.Profile = duct.Shape == ConnectorProfileType.Round ? SizeProfile.Diameter : SizeProfile.WidthHeight;

                var collector = new FilteredElementCollector(document).WhereElementIsNotElementType()
                    .OfCategoryId(category);
                foreach (Element element in collector)
                {
                    if (element.GetTypeId() != type.Id || element is RevitLinkInstance) continue;
                    sources.Items.Add(new SourceItem { Element = element, Size = ReadSize(element, sources.Profile, pipe, tray) });
                }
            }
            sourceGroups[sourceType] = sources;
            return sources;
        }

        private static SizeSample ReadSize(Element element, SizeProfile profile, bool pipe, bool tray)
        {
            if (profile == SizeProfile.Diameter)
                return new SizeSample { Diameter = ReadMillimetres(element, pipe
                    ? BuiltInParameter.RBS_PIPE_DIAMETER_PARAM : BuiltInParameter.RBS_CURVE_DIAMETER_PARAM) };
            if (profile == SizeProfile.WidthHeight)
            {
                return new SizeSample
                {
                    Width = ReadMillimetres(element, tray ? BuiltInParameter.RBS_CABLETRAY_WIDTH_PARAM : BuiltInParameter.RBS_CURVE_WIDTH_PARAM),
                    Height = ReadMillimetres(element, tray ? BuiltInParameter.RBS_CABLETRAY_HEIGHT_PARAM : BuiltInParameter.RBS_CURVE_HEIGHT_PARAM)
                };
            }
            return new SizeSample();
        }

        private static decimal? ReadMillimetres(Element element, BuiltInParameter id)
        {
            var parameter = element.get_Parameter(id);
            if (parameter?.HasValue != true || parameter.StorageType != StorageType.Double) return null;
            double millimetres = UnitUtils.ConvertFromInternalUnits(parameter.AsDouble(), UnitTypeId.Millimeters);
            return millimetres > 0 ? decimal.Round((decimal)millimetres, 6) : (decimal?)null;
        }

        private SourceTotal GetSourceTotal(SourceGroup sources, SizeCondition size, QuantityParameter basis)
        {
            string key = SizeCondition.Key(size) + ";" + QuantityParameter.Key(basis);
            if (sources.Totals.TryGetValue(key, out SourceTotal cached)) return cached;
            var total = new SourceTotal();
            foreach (var item in sources.Items)
            {
                if (SizeCondition.Restricted(size) && !size.Matches(item.Size)) continue;
                total.Count++;
                if (!TryQuantity(FindQuantityParameter(item.Element, basis), !QuantityParameter.IsDefault(basis), out decimal number))
                {
                    total.Error = $"«{QuantityParameter.Label(basis)}» отсутствует, пусто или не является числом у элемента {item.Element.Id}.";
                    break;
                }
                total.Total += number;
            }
            sources.Totals[key] = total;
            return total;
        }

        private Parameter FindQuantityParameter(Element element, QuantityParameter basis)
        {
            if (QuantityParameter.IsDefault(basis)) return GetParameter(element, Quantity);
            switch (basis.Kind)
            {
                case QuantityParameterKind.BuiltIn:
                    return Enum.TryParse(basis.Id, out BuiltInParameter builtIn) ? element.get_Parameter(builtIn) : null;
                case QuantityParameterKind.Shared:
                    return Guid.TryParse(basis.Id, out Guid sharedId) ? element.get_Parameter(sharedId) : null;
                case QuantityParameterKind.Project:
                    var definition = (document.GetElement(basis.Id) as ParameterElement)?.GetDefinition();
                    return definition == null ? null : element.get_Parameter(definition);
                default:
                    return null;
            }
        }

        public void Calculate(Row row, IReadOnlyDictionary<string, Record> resources)
        {
            row.Result = 0;
            row.SourceQuantity = 0;
            row.CalculationError = null;
            row.InvalidInput = false;
            row.SupportsSizes = false;
            try
            {
                if (string.IsNullOrWhiteSpace(row.Data.Type))
                    throw new InvalidOperationException("Выберите типоразмер.");
                var sources = GetSources(row.Data.Type);
                row.SupportsSizes = sources.Profile != SizeProfile.Unsupported || SizeCondition.Restricted(row.Data.Size);
                if (sources.TypeExists && row.Data.Size != null && !row.Data.Size.IsValidFor(sources.Profile))
                    throw new InvalidOperationException("Условие размера не подходит этому типоразмеру. Выберите доступный размер.");
                if (row.Data.Resource == null || !resources.TryGetValue(row.Data.Resource, out Record resource))
                    throw new InvalidOperationException("Выберите ресурс.");
                var source = GetSourceTotal(sources, row.Data.Size, row.Data.QuantityBasis);
                if (source.Error != null)
                {
                    row.CalculationError = source.Error;
                    return;
                }
                row.SourceQuantity = source.Total;
                if (source.Count == 0) return;
                decimal amount = Numbers.PositiveOrZero(Value(resource, Quantity), Quantity + " ресурса");
                decimal coefficient = Numbers.PositiveOrZero(row.Data.Coefficient, "Коэф.");
                row.Result = Numbers.CalculatedQuantity(amount, source.Total, coefficient);
                if (row.Result < 0) throw new InvalidOperationException("Количество по элементам не может быть отрицательным.");
            }
            catch (Exception exception)
            {
                row.Result = 0;
                row.InvalidInput = true;
                row.CalculationError = exception.Message;
            }
        }

        public static string Value(Record record, string name) => record.Values.TryGetValue(name, out string value) ? value : "";

        public Record SaveFree(Record draft, string configurationName, Record previous)
        {
            var updated = draft.Copy();
            var values = FreePosition.ValuesToWrite(updated, previous);
            Run("Применить строку свободного добавления", () =>
            {
                var existing = FindInstance(updated);
                var item = existing ?? CreateInstance();
                WriteValues(item, values, existing != null);
                WriteParameter(item, item.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS),
                    "Комментарии", configurationName, true);
                SetWorkset(item, updated.Workset);
                updated.Element = item.UniqueId;
                WriteRecord(updated);
            });
            return updated;
        }

        private FamilyInstance CreateInstance()
        {
            var symbol = family.GetFamilySymbolIds().Select(id => document.GetElement(id) as FamilySymbol)
                .Where(type => type != null).OrderBy(type => type.Name).FirstOrDefault();
            if (symbol == null) throw new InvalidOperationException("В семействе 999_Пустышка отсутствует типоразмер.");
            if (!symbol.IsActive) { symbol.Activate(); document.Regenerate(); }

            FamilyInstance item;
            if (family.FamilyPlacementType == FamilyPlacementType.OneLevelBased)
            {
                var level = new FilteredElementCollector(document).OfClass(typeof(Level)).Cast<Level>()
                    .OrderBy(candidate => Math.Abs(candidate.ProjectElevation)).FirstOrDefault();
                if (level == null) throw new InvalidOperationException("Для размещения семейства в проекте требуется уровень.");
                item = document.Create.NewFamilyInstance(XYZ.Zero, symbol, level, StructuralType.NonStructural);
            }
            else
            {
                item = document.Create.NewFamilyInstance(XYZ.Zero, symbol, StructuralType.NonStructural);
            }
            document.Regenerate();
            if (item.Location is LocationPoint location && !location.Point.IsAlmostEqualTo(XYZ.Zero))
                ElementTransformUtils.MoveElement(document, item.Id, XYZ.Zero.Subtract(location.Point));
            return item;
        }

        private void SetWorkset(FamilyInstance item, string name)
        {
            if (!document.IsWorkshared || string.IsNullOrWhiteSpace(name)) return;
            var workset = new FilteredWorksetCollector(document).OfKind(WorksetKind.UserWorkset).FirstOrDefault(w => w.Name == name);
            if (workset == null) throw new InvalidOperationException($"Рабочий набор «{name}» не найден.");
            if (item.WorksetId == workset.Id) return;
            var parameter = item.get_Parameter(BuiltInParameter.ELEM_PARTITION_PARAM);
            if (parameter == null || parameter.IsReadOnly || !parameter.Set(workset.Id.IntegerValue))
                throw new InvalidOperationException($"Не удалось назначить рабочий набор «{name}».");
        }

        public Record SaveRule(Row row, IReadOnlyDictionary<string, Record> resources)
        {
            Calculate(row, resources);
            if (row.InvalidInput) throw new InvalidOperationException(row.CalculationError);
            var updated = row.Data.Copy();
            Run("Применить строку расчёта", () =>
            {
                ApplyRule(updated, resources[updated.Resource], row.Result);
                WriteRecord(updated);
            });
            return updated;
        }

        private void ApplyRule(Record rule, Record resource, decimal result)
        {
            var existing = FindInstance(rule);
            rule.LastQuantity = result;
            if (result == 0)
            {
                if (existing != null) document.Delete(existing.Id);
                rule.Element = null;
                return;
            }
            var item = existing ?? CreateInstance();
            WriteValues(item, rule.WithResourceValues(resource, Quantity, result), existing != null);
            rule.Element = item.UniqueId;
        }

        public void SaveRecord(Record data) => Run("Сохранить настройки немоделируемых элементов", () => WriteRecord(data));

        public void SaveConfiguration(Record configuration, IEnumerable<Record> positions)
        {
            Run("Сохранить конфигурацию немоделируемых элементов", () =>
            {
                WriteRecord(configuration);
                foreach (var position in positions)
                {
                    var instance = FindInstance(position);
                    if (instance == null) continue;
                    WriteParameter(instance, instance.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS),
                        "Комментарии", configuration.Name, true);
                }
            });
        }

        public List<Record> SaveResource(Record resource, IEnumerable<Record> resources, IEnumerable<Record> rules)
        {
            if (string.IsNullOrWhiteSpace(resource.Name)) throw new InvalidOperationException("Введите код ресурса.");
            if (resources.Any(other => other.Key != resource.Key && string.Equals(other.Name, resource.Name, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException($"Код «{resource.Name}» уже есть в справочнике.");
            Numbers.PositiveOrZero(Value(resource, Quantity), Quantity + " ресурса");
            var updatedResources = resources.Where(item => item.Key != resource.Key).ToDictionary(item => item.Key);
            updatedResources[resource.Key] = resource;
            var changedRules = new List<Record>();
            Run("Сохранить ресурс и обновить его экземпляры", () =>
            {
                WriteRecord(resource);
                foreach (var original in rules.Where(rule => rule.Resource == resource.Key && HasInstance(rule)))
                {
                    var rule = original.Copy();
                    var row = new Row { Data = rule };
                    Calculate(row, updatedResources);
                    if (row.InvalidInput) throw new InvalidOperationException(row.CalculationError);
                    ApplyRule(rule, resource, row.Result);
                    WriteRecord(rule);
                    changedRules.Add(rule);
                }
            });
            return changedRules;
        }

        public void DeleteRows(IEnumerable<Record> records)
        {
            Run("Удалить немоделируемые позиции", () =>
            {
                foreach (var record in records)
                {
                    var element = FindInstance(record);
                    if (element != null) document.Delete(element.Id);
                    RemoveRecord(record);
                }
            });
        }

        private static Parameter GetParameter(Element element, string name)
        {
            var parameters = element.GetParameters(name);
            if (parameters.Count > 1) throw new InvalidOperationException($"Найдено несколько параметров «{name}».");
            return parameters.FirstOrDefault();
        }

        private static ForgeTypeId GetQuantityUnit(Parameter parameter)
        {
            if (parameter.StorageType != StorageType.Double) return null;
            try
            {
                var unit = parameter.GetUnitTypeId();
                return unit != null && UnitUtils.IsUnit(unit) ? unit : null;
            }
            catch (Autodesk.Revit.Exceptions.InvalidOperationException) { return null; }
        }

        private static bool TryQuantity(Parameter parameter, bool convertUnits, out decimal result)
        {
            result = 0;
            if (parameter == null || !parameter.HasValue) return false;
            switch (parameter.StorageType)
            {
                case StorageType.Integer: result = parameter.AsInteger(); return true;
                case StorageType.Double:
                    double value = parameter.AsDouble();
                    var unit = convertUnits ? GetQuantityUnit(parameter) : null;
                    if (unit != null) value = UnitUtils.ConvertFromInternalUnits(value, unit);
                    result = Convert.ToDecimal(value, CultureInfo.InvariantCulture);
                    return true;
                case StorageType.String: return Numbers.Read(parameter.AsString(), out result);
                default: return false;
            }
        }

        private static void WriteValues(Element item, Dictionary<string, string> fields, bool existing)
        {
            foreach (var field in fields)
            {
                var parameter = GetParameter(item, field.Key);
                if (string.IsNullOrEmpty(field.Value) && (!existing || parameter == null || parameter.IsReadOnly)) continue;
                WriteParameter(item, parameter, field.Key, field.Value, !string.IsNullOrEmpty(field.Value));
            }
        }

        private static void WriteParameter(Element item, Parameter parameter, string name, string value, bool required, bool numericValue = false)
        {
            value = value ?? "";
            if (parameter == null || parameter.IsReadOnly)
            {
                if (required) throw new InvalidOperationException($"Параметр экземпляра «{name}» отсутствует или недоступен для записи.");
                return;
            }
            bool success;
            switch (parameter.StorageType)
            {
                case StorageType.String:
                    success = parameter.AsString() == value || parameter.Set(value);
                    break;
                case StorageType.Integer:
                    int integer;
                    if (string.IsNullOrWhiteSpace(value)) integer = 0;
                    else if (!int.TryParse(value, out integer))
                    {
                        if (value.Equals("да", StringComparison.OrdinalIgnoreCase)) integer = 1;
                        else if (value.Equals("нет", StringComparison.OrdinalIgnoreCase)) integer = 0;
                        else throw new InvalidOperationException($"«{name}» ожидает целое число.");
                    }
                    success = parameter.AsInteger() == integer || parameter.Set(integer);
                    break;
                case StorageType.Double:
                    if (numericValue || name == Quantity || string.IsNullOrWhiteSpace(value))
                    {
                        decimal quantity = string.IsNullOrWhiteSpace(value) ? 0 : Numbers.PositiveOrZero(value, name);
                        success = parameter.AsDouble() == (double)quantity || parameter.Set((double)quantity);
                    }
                    else
                    {
                        success = parameter.AsValueString() == value || parameter.SetValueString(value);
                    }
                    break;
                case StorageType.ElementId:
                    success = string.IsNullOrWhiteSpace(value)
                        ? parameter.AsElementId() == ElementId.InvalidElementId || parameter.Set(ElementId.InvalidElementId)
                        : parameter.AsValueString() == value || parameter.SetValueString(value);
                    break;
                default: success = false; break;
            }
            if (!success) throw new InvalidOperationException($"Не удалось записать значение «{value}» в параметр «{name}» элемента {item.Id}.");
        }

        private void Run(string name, Action action)
        {
            using (var transaction = new Transaction(document, name))
            {
                if (transaction.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Не удалось начать запись в проект Revit.");
                var errors = new FailureCapture();
                transaction.SetFailureHandlingOptions(transaction.GetFailureHandlingOptions()
                    .SetFailuresPreprocessor(errors).SetClearAfterRollback(true));
                action();
                if (transaction.Commit() != TransactionStatus.Committed)
                    throw new InvalidOperationException(errors.Message ?? "Revit отклонил запись изменений.");
            }
        }

        private sealed class SourceTotal
        {
            public int Count;
            public decimal Total;
            public string Error;
        }

        private sealed class SourceGroup
        {
            public bool TypeExists;
            public SizeProfile Profile;
            public readonly List<SourceItem> Items = new List<SourceItem>();
            public readonly Dictionary<string, SourceTotal> Totals = new Dictionary<string, SourceTotal>();
            public List<QuantityOption> QuantityOptions;
        }

        private sealed class SourceItem
        {
            public Element Element;
            public SizeSample Size;
        }

        private sealed class FailureCapture : IFailuresPreprocessor
        {
            public string Message { get; private set; }

            public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
            {
                foreach (var failure in accessor.GetFailureMessages())
                {
                    if (failure.GetSeverity() == FailureSeverity.Warning)
                    {
                        if (failure.GetFailureDefinitionId() == BuiltInFailures.OverlapFailures.DuplicateInstances)
                            accessor.DeleteWarning(failure);
                        continue;
                    }
                    Message = failure.GetDescriptionText();
                    return FailureProcessingResult.ProceedWithRollBack;
                }
                return FailureProcessingResult.Continue;
            }
        }
    }
}
