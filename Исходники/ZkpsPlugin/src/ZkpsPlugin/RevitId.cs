using Autodesk.Revit.DB;

namespace ZkpsPlugin
{
    internal static class RevitId
    {
        public static long Value(ElementId id)
        {
#if REVIT2024
            return id.Value;
#else
            return id.IntegerValue;
#endif
        }
    }
}
