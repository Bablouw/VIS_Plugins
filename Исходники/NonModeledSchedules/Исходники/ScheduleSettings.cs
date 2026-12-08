using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Text;

namespace NonModeled
{
    [DataContract]
    internal sealed class ScheduleParameterMap
    {
        public const string StorageKey = "$ScheduleParameterMap";
        public const string Position = "UNI_Позиция";
        public const string GroupOne = "ADSK_Группирование";
        public const string GroupTwo = "UNI_Группирование";

        public static readonly (string Key, string Caption)[] Fields =
        {
            (Position, "Позиция"),
            (FreePosition.Name, "Наименование"),
            ("ADSK_Марка", "Марка"),
            ("ADSK_Код изделия", "Код изделия"),
            ("ADSK_Завод-изготовитель", "Завод-изготовитель"),
            ("ADSK_Единица измерения", "Единица измерения"),
            (FreePosition.Quantity, "Количество"),
            ("ADSK_Масса_Текст", "Масса"),
            ("ADSK_Примечание", "Примечание")
        };
        public static readonly (string Key, string Caption)[] GroupFields =
        {
            (GroupOne, "Группировка 1"),
            (GroupTwo, "Группировка 2")
        };

        [DataMember]
        public Dictionary<string, QuantityParameter> Overrides { get; set; } = new Dictionary<string, QuantityParameter>(StringComparer.Ordinal);
        [DataMember]
        public List<string> Omitted { get; set; } = new List<string>();
        public bool IsDefault => Overrides.Count == 0 && (Omitted == null || Omitted.Count == 0);

        public bool Includes(string key) => Omitted?.Contains(key) != true;

        public QuantityParameter Reference(string key) =>
            Overrides.TryGetValue(key, out QuantityParameter parameter) ? parameter : null;

        public string Name(string key) => Reference(key)?.Name ?? key;

        public static ScheduleParameterMap Read(Record record)
        {
            if (record != null && record.Values.TryGetValue(StorageKey, out string value))
            {
                var map = Json.Read<ScheduleParameterMap>(value);
                if (map?.Overrides != null) return map;
            }
            return new ScheduleParameterMap();
        }

        public void Store(Record record)
        {
            var bindings = new ScheduleParameterMap();
            foreach (var field in Fields)
            {
                if (!Includes(field.Key)) bindings.Omitted.Add(field.Key);
                else if (Reference(field.Key) is QuantityParameter parameter) bindings.Overrides.Add(field.Key, parameter);
            }
            if (!bindings.IsDefault) record.Values[StorageKey] = Json.Write(bindings);
            else record.Values.Remove(StorageKey);
        }
    }

    internal sealed class ScheduleParameterOption
    {
        public string ParameterId { get; set; }
        public QuantityParameter Reference { get; set; }
        public string Caption { get; set; }
        public bool Omit { get; set; }
        public bool CanHoldQuantity { get; set; }
    }

    internal sealed class ScheduleSettings
    {
        public ScheduleParameterMap Map { get; set; }
        public List<ScheduleParameterOption> Options { get; } = new List<ScheduleParameterOption>();

        public ScheduleParameterOption Match(QuantityParameter reference)
        {
            var exact = Options.FirstOrDefault(option => QuantityParameter.Key(option.Reference) == QuantityParameter.Key(reference));
            if (exact != null || reference.Kind != QuantityParameterKind.Project) return exact;
            var sameName = Options.Where(option => option.Reference.Kind == QuantityParameterKind.Project &&
                option.Reference.Name == reference.Name).Take(2).ToList();
            return sameName.Count == 1 ? sameName[0] : null;
        }
    }

    internal sealed class ScheduleSettingsStore
    {
        private readonly string path;

        public ScheduleSettingsStore() : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "NonModeledSchedules", "Settings.json")) { }

        internal ScheduleSettingsStore(string path) { this.path = path; }

        public ScheduleParameterMap Read()
        {
            ValidateLocalPath(path);
            return File.Exists(path) ? Json.Read<ScheduleParameterMap>(File.ReadAllText(path, Encoding.UTF8)) : null;
        }

        public void Save(ScheduleParameterMap settings)
        {
            ValidateLocalPath(path);
            string directory = Path.GetDirectoryName(path);
            Directory.CreateDirectory(directory);
            string temporary = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllText(temporary, Json.Write(settings), new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else
                {
                    try { File.Move(temporary, path); }
                    catch (IOException) when (File.Exists(path)) { File.Replace(temporary, path, null); }
                }
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        private static void ValidateLocalPath(string path)
        {
            string root = Path.GetPathRoot(path);
            if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal) || new DriveInfo(root).DriveType == DriveType.Network)
                throw new InvalidOperationException("Для настроек нужна локальная папка профиля Windows.");
            for (string part = path; !string.IsNullOrEmpty(part); part = Path.GetDirectoryName(part))
            {
                if ((File.Exists(part) || Directory.Exists(part)) && (File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException("Папка настроек перенаправлена. Используйте локальный профиль Windows.");
            }
        }
    }
}
