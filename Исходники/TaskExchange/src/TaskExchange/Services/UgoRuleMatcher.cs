using System;
using TaskExchange.Models;

namespace TaskExchange.Services
{
    internal static class UgoRuleMatcher
    {
        public static SymbolRule Match(AssignmentRow row, ExchangeConfiguration configuration)
        {
            if (configuration == null) return null;
            SymbolRule fallback = null;
            foreach (SymbolRule rule in configuration.SymbolRules)
            {
                if (string.IsNullOrWhiteSpace(rule.ParameterName) || string.IsNullOrWhiteSpace(rule.SymbolTypeName))
                    continue;
                if (!row.RuleValues.TryGetValue(rule.ParameterName, out string actual)) continue;

                string condition = (rule.Condition ?? string.Empty).Trim().ToLowerInvariant();
                if (string.IsNullOrWhiteSpace(rule.Value))
                {
                    if (condition == "содержит" && fallback == null) fallback = rule;
                    continue;
                }

                bool matches;
                switch (condition)
                {
                    case "равно": matches = string.Equals(actual, rule.Value, StringComparison.OrdinalIgnoreCase); break;
                    case "не равно": matches = !string.Equals(actual, rule.Value, StringComparison.OrdinalIgnoreCase); break;
                    case "начинается с": matches = actual.StartsWith(rule.Value, StringComparison.OrdinalIgnoreCase); break;
                    default: matches = actual.IndexOf(rule.Value, StringComparison.OrdinalIgnoreCase) >= 0; break;
                }
                if (matches) return rule;
            }
            return fallback;
        }
    }
}
