using System;
using UniVRM10;

namespace VmmPatches.Runtime
{
    public static class JawResponse
    {
        public static float Adjust(ExpressionKey key, float value)
        {
            var options = PatchConfig.Instance.jawResponse;
            if (!options.enabled) return value;
            switch (key.Preset)
            {
                case ExpressionPreset.aa:
                case ExpressionPreset.ih:
                case ExpressionPreset.ou:
                case ExpressionPreset.ee:
                case ExpressionPreset.oh:
                    break;
                case ExpressionPreset.custom:
                    foreach (string expression in options.customExpressions)
                        if (String.Equals(key.Name, expression, StringComparison.OrdinalIgnoreCase))
                            return Curve(options, value);
                    return value;
                default: return value;
            }
            return Curve(options, value);
        }

        private static float Curve(PatchConfig.JawOptions options, float value)
        {
            double normalized = (value - options.deadzone) / (1 - options.deadzone);
            return (float)Math.Pow(Math.Max(0, Math.Min(1, normalized)), options.gamma);
        }
    }
}
