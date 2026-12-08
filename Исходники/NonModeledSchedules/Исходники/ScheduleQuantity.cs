using System;
using System.Runtime.Serialization;

namespace NonModeled
{
    [DataContract]
    internal sealed class ScheduleQuantityRule
    {
        // The existing position record preserves this entry when edited by either edition.
        public const string RecordKey = "$ScheduleQuantity";

        [DataMember] public string SourceType { get; set; }
        [DataMember] public string SourceGroup { get; set; }
        [DataMember] public string SourceLabel { get; set; }
        [DataMember] public QuantityParameter Parameter { get; set; }
        [DataMember] public string Unit { get; set; }
        [DataMember] public decimal Coefficient { get; set; }

        public static decimal Calculate(decimal total, decimal coefficient) =>
            Numbers.CalculatedQuantity(1, decimal.Round(total, 10), coefficient);
    }

    internal sealed class ScheduleQuantitySource
    {
        public string Type { get; set; }
        public string Group { get; set; }
        public string Label { get; set; }
        public int Count { get; set; }
    }

    internal sealed class ScheduleQuantityOption
    {
        public QuantityParameter Parameter { get; set; }
        public string Unit { get; set; }
        public string UnitLabel { get; set; }
        public int Priority { get; set; }
        public string Label => string.IsNullOrEmpty(UnitLabel) ? Parameter.Name : $"{Parameter.Name} ({UnitLabel})";
    }

    internal sealed class ScheduleQuantityStatus
    {
        public Record Position { get; set; }
        public ScheduleGroup Group { get; set; }
        public string SourceLabel { get; set; }
        public string Previous { get; set; }
        public decimal? Current { get; set; }
        public string Error { get; set; }
        public bool NeedsUpdate => Current.HasValue && (!Numbers.Read(Previous, out decimal previous) || previous != Current);
        public string Caption => Error ?? (NeedsUpdate ? $"{Previous} → {Numbers.Write(Current.Value)}" : "ƒx");
        public string Details => string.IsNullOrEmpty(SourceLabel) ? Caption : $"{Caption}. Источник: {SourceLabel}";
    }
}
