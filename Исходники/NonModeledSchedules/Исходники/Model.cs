using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text;

namespace NonModeled
{
    public enum RecordKind { Configuration, Free, Resource, Rule, Columns, QuantitySetting, SchedulePosition }

    public enum QuantityParameterKind { BuiltIn, Shared, Project, Default }

    public sealed class QuantityParameter
    {
        public QuantityParameterKind Kind { get; set; }
        public string Id { get; set; }
        public string Name { get; set; }

        internal static QuantityParameter Default() => new QuantityParameter { Kind = QuantityParameterKind.Default };
        internal static bool IsDefault(QuantityParameter parameter) => parameter == null || parameter.Kind == QuantityParameterKind.Default;
        internal static string Key(QuantityParameter parameter) => IsDefault(parameter) ? "" : parameter.Kind + ":" + parameter.Id;
        internal static string Label(QuantityParameter parameter) => IsDefault(parameter) ? FreePosition.Quantity : parameter.Name;
        internal QuantityParameter Copy() => (QuantityParameter)MemberwiseClone();

        internal static void RestoreLegacyChoices(IReadOnlyCollection<Record> records)
        {
            var legacy = records.Where(record => record.Kind == RecordKind.QuantitySetting && record.Type != null)
                .GroupBy(record => record.Type)
                .ToDictionary(group => group.Key, group => group.OrderBy(record => record.Key).First().QuantityBasis);
            foreach (var row in records.Where(record => record.Kind == RecordKind.Rule && record.QuantityBasis == null))
            {
                var basis = row.Type != null && legacy.TryGetValue(row.Type, out QuantityParameter selected) ? selected : null;
                row.QuantityBasis = basis?.Copy() ?? Default();
            }
        }
    }

    internal sealed class QuantityOption
    {
        public QuantityParameter Parameter { get; }
        public string Units { get; }

        public QuantityOption(QuantityParameter parameter, string units = null)
        {
            Parameter = parameter;
            Units = units;
        }
    }

    public sealed class Record
    {
        public string Key { get; set; } = Guid.NewGuid().ToString("N");
        public RecordKind Kind { get; set; }
        public string Name { get; set; }
        public string Configuration { get; set; }
        public string Resource { get; set; }
        public string Type { get; set; }
        public string TypeLabel { get; set; }
        public string Workset { get; set; }
        public string Element { get; set; }
        public string Coefficient { get; set; } = "1";
        public decimal LastQuantity { get; set; }
        public SizeCondition Size { get; set; }
        public QuantityParameter QuantityBasis { get; set; }
        public Dictionary<string, string> Values { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);

        public Record Copy()
        {
            var result = (Record)MemberwiseClone();
            result.Values = new Dictionary<string, string>(Values, StringComparer.Ordinal);
            result.Size = Size?.Copy();
            result.QuantityBasis = QuantityBasis?.Copy();
            return result;
        }

        public Dictionary<string, string> WithResourceValues(Record resource, string quantityName, decimal quantity)
        {
            var resolved = new Dictionary<string, string>(resource.Values, StringComparer.Ordinal);
            foreach (var field in Values)
            {
                if (!string.IsNullOrWhiteSpace(field.Value) || !resolved.ContainsKey(field.Key))
                    resolved[field.Key] = field.Value;
            }
            resolved[quantityName] = Numbers.Write(quantity);
            return resolved;
        }
    }

    public sealed class ExchangeFile
    {
        public int Format { get; set; } = 1;
        public List<ExchangeResource> Resources { get; set; } = new List<ExchangeResource>();
    }

    public sealed class ExchangeResource
    {
        public string Code { get; set; }
        public Dictionary<string, string> Parameters { get; set; }
    }

    internal static class Json
    {
        private static DataContractJsonSerializer Serializer<T>() => new DataContractJsonSerializer(
            typeof(T), new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true });

        public static string Write<T>(T data)
        {
            using (var stream = new MemoryStream())
            {
                Serializer<T>().WriteObject(stream, data);
                return Encoding.UTF8.GetString(stream.ToArray());
            }
        }

        public static T Read<T>(string text)
        {
            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(text.TrimStart('\uFEFF'))))
                return (T)Serializer<T>().ReadObject(stream);
        }
    }

    internal static class Numbers
    {
        public static bool Read(string text, out decimal number)
        {
            return decimal.TryParse(text?.Trim().Replace(',', '.'), NumberStyles.AllowLeadingSign |
                NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out number);
        }

        public static string Write(decimal number) => number.ToString(CultureInfo.InvariantCulture);

        public static decimal CalculatedQuantity(decimal resourceQuantity, decimal sourceQuantity, decimal coefficient) =>
            decimal.Ceiling(resourceQuantity * sourceQuantity * coefficient);

        public static decimal PositiveOrZero(string text, string name)
        {
            if (!Read(text, out decimal number) || number < 0)
                throw new InvalidOperationException($"«{name}» должно содержать неотрицательное число.");
            return number;
        }
    }

    internal static class FreePosition
    {
        public const string Name = "ADSK_Наименование";
        public const string Quantity = "ADSK_Количество";

        public static Dictionary<string, string> ValuesToWrite(Record draft, Record previous)
        {
            if (!draft.Values.TryGetValue(Name, out string name) || string.IsNullOrWhiteSpace(name))
                throw new InvalidOperationException("Заполните наименование.");
            if (!draft.Values.TryGetValue(Quantity, out string quantity) || string.IsNullOrWhiteSpace(quantity))
                throw new InvalidOperationException("Заполните количество.");
            Numbers.PositiveOrZero(quantity, "Количество");

            var values = draft.Values.Where(field => !string.IsNullOrWhiteSpace(field.Value))
                .ToDictionary(field => field.Key, field => field.Value, StringComparer.Ordinal);
            if (previous != null)
            {
                foreach (var field in previous.Values)
                {
                    if (!string.IsNullOrWhiteSpace(field.Value) && !values.ContainsKey(field.Key))
                        values.Add(field.Key, "");
                }
            }
            return values;
        }
    }

    internal sealed class Row : INotifyPropertyChanged
    {
        public Record Data { get; set; }
        public string Error { get; set; }
        public decimal SourceQuantity { get; set; }
        public decimal Result { get; set; }
        public string CalculationError { get; set; }
        public bool InvalidInput { get; set; }
        public bool SupportsSizes { get; set; }
        public string SizeCaption => SizeCondition.Describe(Data.Size);
        public string QuantityCaption => QuantityParameter.Label(Data.QuantityBasis) + " ▾";
        public string Message => Error ?? CalculationError;
        public bool HasError => !string.IsNullOrEmpty(Message);
        public event PropertyChangedEventHandler PropertyChanged;

        public void NotifyCalculation()
        {
            foreach (string name in new[] { nameof(SourceQuantity), nameof(Result), nameof(Message), nameof(HasError),
                nameof(SupportsSizes), nameof(SizeCaption), nameof(QuantityCaption) })
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }

    internal sealed class Choice : INotifyPropertyChanged
    {
        private bool hasPending;
        public string Id { get; }
        public string Label { get; }
        public string Category { get; }
        public string Family { get; }
        public string PickerLabel => string.IsNullOrEmpty(Family) || Family == Label ? Label : Family + " : " + Label;

        public bool HasPending
        {
            get => hasPending;
            set
            {
                if (hasPending == value) return;
                hasPending = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasPending)));
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;
        public Choice(string id, string label, string category = null, string family = null)
        {
            Id = id;
            Label = label;
            Category = category;
            Family = family;
        }
        public override string ToString() => Label;
    }
}
