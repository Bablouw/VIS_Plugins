using System;
using System.Globalization;
using System.Linq;

namespace NonModeled
{
    public enum SizeMode { Any, Exact, Range }

    public sealed class SizeInterval
    {
        public decimal From { get; set; }
        public decimal To { get; set; }

        internal bool Matches(decimal? size) => size.HasValue && size.Value >= From && size.Value <= To;
        internal bool IsValid(SizeMode mode) => From > 0 && To >= From && (mode != SizeMode.Exact || From == To);
        internal SizeInterval Copy() => (SizeInterval)MemberwiseClone();
        internal string Caption(SizeMode mode) => mode == SizeMode.Exact
            ? Format(From) : Format(From) + "–" + Format(To);
        internal string Key => From.ToString("0.######", CultureInfo.InvariantCulture) + ":" + To.ToString("0.######", CultureInfo.InvariantCulture);
        internal static string Format(decimal value) => value.ToString("0.######", CultureInfo.GetCultureInfo("ru-RU"));
        internal static bool Intersects(SizeInterval left, SizeInterval right) =>
            left == null || right == null || left.From <= right.To && right.From <= left.To;
    }

    public sealed class SizeCondition
    {
        public SizeMode Mode { get; set; }
        public SizeInterval Diameter { get; set; }
        public SizeInterval Width { get; set; }
        public SizeInterval Height { get; set; }

        internal static bool Restricted(SizeCondition condition) => condition != null && condition.Mode != SizeMode.Any;

        internal SizeCondition Copy() => new SizeCondition
        {
            Mode = Mode, Diameter = Diameter?.Copy(), Width = Width?.Copy(), Height = Height?.Copy()
        };

        internal static string Key(SizeCondition condition) => Restricted(condition)
            ? string.Join("|", condition.Mode.ToString(), condition.Diameter?.Key, condition.Width?.Key, condition.Height?.Key)
            : "";

        internal static string Describe(SizeCondition condition)
        {
            if (!Restricted(condition)) return "Все размеры";
            return string.Join(", ", new[]
            {
                DimensionText("Диаметр", condition.Diameter, condition.Mode),
                DimensionText("Ширина", condition.Width, condition.Mode),
                DimensionText("Высота", condition.Height, condition.Mode)
            }.Where(part => part != null));
        }

        private static string DimensionText(string name, SizeInterval bounds, SizeMode mode) =>
            bounds == null ? null : name + " " + bounds.Caption(mode) + " мм";

        internal bool IsValidFor(SizeProfile profile)
        {
            if (Mode == SizeMode.Any) return true;
            if (Mode != SizeMode.Exact && Mode != SizeMode.Range) return false;
            if (profile == SizeProfile.Diameter)
                return Diameter?.IsValid(Mode) == true && Width == null && Height == null;
            return profile == SizeProfile.WidthHeight && Diameter == null && (Width != null || Height != null)
                && (Width?.IsValid(Mode) ?? true) && (Height?.IsValid(Mode) ?? true);
        }

        internal bool Matches(SizeSample size) => Mode == SizeMode.Any ||
            (Diameter?.Matches(size.Diameter) ?? true) && (Width?.Matches(size.Width) ?? true) && (Height?.Matches(size.Height) ?? true);

        internal static bool Conflicts(Record first, Record second)
        {
            if (first.Key == second.Key || first.Type != second.Type || string.IsNullOrEmpty(first.Resource) || first.Resource != second.Resource)
                return false;
            var left = first.Size;
            var right = second.Size;
            if (!Restricted(left) && !Restricted(right)) return false;
            return SizeInterval.Intersects(left?.Diameter, right?.Diameter)
                && SizeInterval.Intersects(left?.Width, right?.Width) && SizeInterval.Intersects(left?.Height, right?.Height);
        }
    }

    internal enum SizeProfile { Unsupported, Diameter, WidthHeight }

    internal struct SizeSample
    {
        public decimal? Diameter;
        public decimal? Width;
        public decimal? Height;
    }
}
