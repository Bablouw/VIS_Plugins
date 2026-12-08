using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;

namespace ZkpsPlugin
{
    internal static class FamilyService
    {
        private const string FamilyName = "М_ЗКПС";

        public static IList<FamilySymbol> EnsureLoaded(Document document)
        {
            IList<FamilySymbol> symbols = FindSymbols(document);
            if (symbols.Count > 0)
                return symbols;

            string path = Path.Combine(Path.GetDirectoryName(typeof(FamilyService).Assembly.Location), FamilyName + ".rfa");
            if (!File.Exists(path))
                throw new FileNotFoundException("Файл марки не найден рядом с плагином.", path);

            using (var transaction = new Transaction(document, "Загрузка марки ЗКПС"))
            {
                transaction.Start();
                if (!document.LoadFamily(path, out Family family))
                {
                    transaction.RollBack();
                    throw new InvalidOperationException("Revit не смог загрузить семейство " + FamilyName + ".");
                }
                transaction.Commit();
            }

            symbols = FindSymbols(document);
            if (symbols.Count == 0)
                throw new InvalidOperationException("В семействе " + FamilyName + " не найдено ни одного типа типовой аннотации.");
            return symbols;
        }

        private static IList<FamilySymbol> FindSymbols(Document document)
        {
            return new FilteredElementCollector(document)
                .OfClass(typeof(FamilySymbol))
                .OfCategory(BuiltInCategory.OST_GenericAnnotation)
                .Cast<FamilySymbol>()
                .Where(x => string.Equals(x.FamilyName, FamilyName, StringComparison.OrdinalIgnoreCase))
                .OrderBy(x => x.Name)
                .ToList();
        }
    }
}
